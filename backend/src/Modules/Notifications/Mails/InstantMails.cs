using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Comments.Contracts;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Moderation.Contracts;
using Platform.Modules.Notifications.Contracts;
using Platform.Modules.Notifications.Settings;
using Platform.Modules.Notifications.Threads;
using Platform.Modules.Posts.Contracts;

namespace Platform.Modules.Notifications.Mails;

/// <summary>
/// The instant mails (E12-07, FR-NOTIFY, ADR-0213): what a person did not read on the site within
/// <see cref="NotificationMailRules.Delay"/> comes as one letter, at most one per <see cref="NotificationMailRules.Gap"/>.
/// Everything is asked again at the moment of sending: whether it was read, whether the person still takes it by mail
/// and did not unsubscribe from its thread,
/// whether they blocked its actor, whether the post and the comment are still shown, whether there is an address.
/// </summary>
public sealed class InstantMails(
    NotificationsDbContext db,
    NotificationLetters letters,
    IAccountMail accounts,
    IPostDirectory posts,
    IShownComments comments,
    IHeldContent moderation,
    IBlogNames blogs,
    IEnumerable<INotificationSuppression> suppressions,
    TimeProvider time)
{
    public const string Template = "notifications";

    /// <summary>The accounts a letter may be due to, the longest waiting first.</summary>
    public Task<List<Guid>> DueAsync(int limit, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var waitedSince = now - NotificationMailRules.Delay;
        var sentAfter = now - NotificationMailRules.Gap;
        return db.WaitingMails.AsNoTracking()
            .Where(w => !db.MailStates.Any(s => s.AccountId == w.AccountId && s.LastInstantAt > sentAfter))
            .GroupBy(w => w.AccountId)
            .Select(g => new { Account = g.Key, First = g.Min(w => w.CreatedAt) })
            .Where(g => g.First <= waitedSince)
            .OrderBy(g => g.First)
            .Take(limit)
            .Select(g => g.Account)
            .ToListAsync(ct);
    }

    /// <summary>Writes the letter to <paramref name="account"/>; <c>false</c> when there is nothing to write.</summary>
    public async Task<bool> SendAsync(Guid account, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await letters.TryLockAsync(account, ct))
        {
            return false;
        }

        var now = time.GetUtcNow();
        var waiting = await db.WaitingMails.AsNoTracking().Where(w => w.AccountId == account).ToListAsync(ct);
        var last = await db.MailStates.AsNoTracking().Where(s => s.AccountId == account)
            .Select(s => s.LastInstantAt).SingleOrDefaultAsync(ct);
        if (!waiting.Any(w => w.CreatedAt <= now - NotificationMailRules.Delay) || last > now - NotificationMailRules.Gap)
        {
            return false;
        }

        var ids = waiting.Select(w => w.NotificationId).ToList();
        var fresh = waiting.Where(w => w.CreatedAt > now - NotificationMailRules.MaxAge).Select(w => w.NotificationId).ToList();
        var rows = (await accounts.ReachableAsync([account], ct)).Contains(account) ? await RowsAsync(account, fresh, ct) : [];
        if (rows.Count > 0)
        {
            await WriteAsync(account, rows, ct);
            (await letters.StateAsync(account, ct)).LastInstantAt = now;
            await db.SaveChangesAsync(ct);
        }

        // Only what was read above: a notification written meanwhile waits for the next letter.
        await db.WaitingMails.Where(w => ids.Contains(w.NotificationId)).ExecuteDeleteAsync(ct);
        await transaction.CommitAsync(ct);
        return rows.Count > 0;
    }

    private Task WriteAsync(Guid account, List<MailRowSource> rows, CancellationToken ct)
    {
        var shown = rows.Take(NotificationMailRules.MaxRows)
            .Select(r => (IReadOnlyDictionary<string, string>)new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["text"] = NotificationMailText.Line(r),
                ["url"] = letters.Url(NotificationMailText.Path(r)),
            })
            .ToList();
        var more = rows.Count - shown.Count;
        return letters.SendAsync(
            account,
            Template,
            MailList.Notifications,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["title"] = rows.Count == 1
                    ? shown[0]["text"]
                    : $"Новых уведомлений: {rows.Count.ToString(CultureInfo.InvariantCulture)}",
                ["notifications_url"] = letters.Url(NotificationMailText.NotificationsPath),
            },
            new Dictionary<string, IReadOnlyList<IReadOnlyDictionary<string, string>>>(StringComparer.Ordinal)
            {
                ["rows"] = shown,
                ["more"] = more > 0
                    ? [new Dictionary<string, string>(StringComparer.Ordinal) { ["count"] = more.ToString(CultureInfo.InvariantCulture) }]
                    : [],
            },
            ct);
    }

    // The rows of the letter, the newest first, grouped like the feed of the site (ADR-0122).
    private async Task<List<MailRowSource>> RowsAsync(Guid account, List<Guid> ids, CancellationToken ct)
    {
        var choices = await NotificationChoices.ReadAsync(db, [account], ct);
        var unread = (await db.Notifications.AsNoTracking()
                .Where(n => ids.Contains(n.Id) && n.RecipientAccountId == account && n.ReadAt == null)
                .ToListAsync(ct))
            .Where(n => choices.IsOn(account, n.Type, NotificationChannel.Mail))
            .ToList();
        // A thread unsubscribed from while its letter waited (E12-08, ADR-0214).
        var muted = await MutedThreads.ReadAsync(db, unread.Select(n => (n.RecipientAccountId, n.Type, n.PostId)), ct);
        unread.RemoveAll(n => muted.Silence(n.RecipientAccountId, n.Type, n.PostId));
        if (unread.Count == 0)
        {
            return [];
        }

        var actors = unread.Select(n => n.ActorAccountId).Where(a => a != Guid.Empty).Distinct().ToList();
        var blocked = new HashSet<Guid>();
        foreach (var suppression in suppressions)
        {
            blocked.UnionWith(await suppression.SuppressedActorsAsync(account, actors, ct));
        }

        // A post held for a moderator or blocked by law stays published, but readers do not see it.
        var held = await moderation.HeldPostsAsync(ct);
        var headlines = await posts.PublishedHeadlinesAsync(
            [.. unread.Where(n => n.PostId != null).Select(n => n.PostId!.Value).Distinct().Except(held)], ct);
        var shownComments = await comments.AmongAsync(
            [.. unread.Where(n => n.CommentId != null).Select(n => n.CommentId!.Value).Distinct()], ct);
        var names = await blogs.FindAsync(
            [.. unread.Where(n => n.BlogId != null).Select(n => n.BlogId!.Value).Distinct()], actors, ct);
        var people = names.Where(b => b.Kind == BlogKind.Personal && b.OwnerAccountId != null)
            .DistinctBy(b => b.OwnerAccountId).ToDictionary(b => b.OwnerAccountId!.Value);
        var topics = names.Where(b => b.Kind == BlogKind.Topic).ToDictionary(b => b.Id, b => b.Title);

        return
        [
            .. unread
                .Where(n => !blocked.Contains(n.ActorAccountId) && StillThere(n, headlines, shownComments))
                .GroupBy(n => n.GroupKey, StringComparer.Ordinal)
                .Select(g => (Newest: g.OrderByDescending(n => n.CreatedAt).ThenByDescending(n => n.Id).First(),
                    Actors: g.Select(n => n.ActorAccountId).Distinct().Count()))
                .OrderByDescending(g => g.Newest.CreatedAt).ThenByDescending(g => g.Newest.Id)
                .Select(g =>
                {
                    var headline = g.Newest.PostId is { } post ? headlines.GetValueOrDefault(post) : null;
                    var actor = people.GetValueOrDefault(g.Newest.ActorAccountId);
                    return new MailRowSource(
                        g.Newest,
                        g.Actors,
                        actor?.Title,
                        actor?.Id,
                        headline?.Title,
                        headline is not null,
                        g.Newest.Type != NotificationType.SubscriptionPost && g.Newest.BlogId is { } topic
                            ? topics.GetValueOrDefault(topic)
                            : null);
                }),
        ];
    }

    // What someone wrote is news only while the recipient can open it. A decision about the recipient's own content and the
    // deletion of a thread are about what is gone, so they are told anyway, without its title.
    private static bool StillThere(
        Notification n, IReadOnlyDictionary<Guid, PostHeadline> headlines, IReadOnlySet<Guid> shownComments) =>
        NotificationSettingsRules.EventOf(n.Type) == NotificationEvent.Moderation
        || ((n.PostId is not { } post || headlines.ContainsKey(post))
            && (n.CommentId is not { } comment || shownComments.Contains(comment)));
}
