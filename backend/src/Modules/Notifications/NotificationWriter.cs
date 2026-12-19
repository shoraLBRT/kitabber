using MassTransit;
using Microsoft.EntityFrameworkCore;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Notifications.Contracts;
using Platform.Modules.Notifications.Mails;
using Platform.Modules.Notifications.Push;
using Platform.Modules.Notifications.Settings;
using Platform.Modules.Notifications.Threads;

namespace Platform.Modules.Notifications;

/// <summary>
/// Adds the notifications the rules ask for (ADR-0092) to the context, without saving: the consumer's inbox saves them
/// with its record (<see cref="Platform.Messaging.ModuleConsumerDefinition{TConsumer, TContext}"/>). A draft is left
/// out when a source of <see cref="INotificationSuppression"/> suppresses its actor for its recipient, or when the
/// recipient already has a notification of the same action — a repeated event, even one with a new message id, adds
/// nothing. Two events of the same action at the same moment meet the unique key; the bus retries the loser, which
/// then finds the notification there.
/// The recipient's settings decide the rest (E12-05, ADR-0212): what they turned off on the site is kept off the feed
/// when push will deliver it — they take it by push and have a browser for it — or when a mail will (E12-07, ADR-0213) —
/// they take it by mail and have an address for it — and is not written otherwise. What they take by mail also waits for
/// its letter (<see cref="WaitingMail"/>). A comment of a thread the recipient unsubscribed from adds nothing in any channel
/// (E12-08, ADR-0214).
/// </summary>
public sealed class NotificationWriter(
    NotificationsDbContext db,
    IEnumerable<INotificationSuppression> suppressions,
    WebPushSettings push,
    NotificationMailSettings mail,
    IAccountMail accounts,
    TimeProvider time)
{
    /// <summary>Adds what is not left out and gives the accounts that got a new notification on the site, each once.</summary>
    public async Task<IReadOnlyList<Guid>> AddAsync(IReadOnlyList<NotificationDraft> drafts, CancellationToken ct) =>
        (await AddNotificationsAsync(drafts, ct)).Recipients;

    /// <summary>
    /// Adds the drafts inside a consumer and, when anyone got a new notification, publishes
    /// <see cref="NotificationsArrived"/> through the consumer's outbox: it leaves with the rows' commit (ADR-0123) and
    /// names the notifications added, for the push (E12-06, ADR-0200).
    /// </summary>
    public async Task AddAndAnnounceAsync(ConsumeContext context, IReadOnlyList<NotificationDraft> drafts)
    {
        ArgumentNullException.ThrowIfNull(context);
        var (recipients, ids) = await AddNotificationsAsync(drafts, context.CancellationToken);
        if (ids.Count > 0)
        {
            await context.Publish(new NotificationsArrived(recipients, ids), context.CancellationToken);
        }
    }

    private async Task<(List<Guid> Recipients, List<Guid> Ids)> AddNotificationsAsync(
        IReadOnlyList<NotificationDraft> drafts, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(drafts);
        var added = new List<Guid>();
        var ids = new List<Guid>();
        var choices = await NotificationChoices.ReadAsync(db, drafts.Select(d => d.RecipientAccountId), ct);
        var muted = await MutedThreads.ReadAsync(db, drafts.Select(d => (d.RecipientAccountId, d.Type, d.PostId)), ct);
        foreach (var draft in drafts)
        {
            if (muted.Silence(draft.RecipientAccountId, draft.Type, draft.PostId))
            {
                continue;
            }

            var onSite = choices.IsOn(draft.RecipientAccountId, draft.Type, NotificationChannel.Site);
            var byMail = mail.Enabled && choices.IsOn(draft.RecipientAccountId, draft.Type, NotificationChannel.Mail);
            if (!onSite && byMail)
            {
                byMail = (await accounts.ReachableAsync([draft.RecipientAccountId], ct)).Count > 0;
            }

            if (!onSite && !byMail && !await PushedAsync(draft, choices, ct))
            {
                continue;
            }

            if (await SuppressedAsync(draft, ct))
            {
                continue;
            }

            var there = await db.Notifications.AnyAsync(
                n => n.RecipientAccountId == draft.RecipientAccountId && n.SourceKey == draft.SourceKey, ct);
            if (there)
            {
                continue;
            }

            var id = Guid.CreateVersion7(time.GetUtcNow());
            ids.Add(id);
            db.Notifications.Add(new Notification
            {
                Id = id,
                RecipientAccountId = draft.RecipientAccountId,
                Type = draft.Type,
                ActorAccountId = draft.ActorAccountId,
                PostId = draft.PostId,
                CommentId = draft.CommentId,
                BlogId = draft.BlogId,
                ReactionKind = draft.ReactionKind,
                Sanction = draft.Sanction,
                Reason = draft.Reason,
                ReasonNote = draft.ReasonNote,
                Rule = draft.Rule,
                Until = draft.Until,
                Achievement = draft.Achievement,
                OnSite = onSite,
                SourceKey = draft.SourceKey,
                CreatedAt = draft.OccurredAt,
            });
            if (byMail)
            {
                db.WaitingMails.Add(new WaitingMail
                {
                    NotificationId = id,
                    AccountId = draft.RecipientAccountId,
                    CreatedAt = time.GetUtcNow(),
                });
            }

            if (onSite && !added.Contains(draft.RecipientAccountId))
            {
                added.Add(draft.RecipientAccountId);
            }
        }

        return (added, ids);
    }

    // Whether push delivers the draft: without a browser a notification off the site would be kept for no one.
    private async Task<bool> PushedAsync(NotificationDraft draft, NotificationChoices choices, CancellationToken ct) =>
        push.Enabled
        && choices.IsOn(draft.RecipientAccountId, draft.Type, NotificationChannel.Push)
        && await db.PushSubscriptions.AnyAsync(s => s.AccountId == draft.RecipientAccountId, ct);

    private async Task<bool> SuppressedAsync(NotificationDraft draft, CancellationToken ct)
    {
        foreach (var suppression in suppressions)
        {
            var suppressed = await suppression.SuppressedActorsAsync(
                draft.RecipientAccountId, [draft.ActorAccountId], ct);
            if (suppressed.Contains(draft.ActorAccountId))
            {
                return true;
            }
        }

        return false;
    }
}
