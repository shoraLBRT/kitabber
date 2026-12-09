using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Platform.Messaging;
using Platform.Modules.Posts.Contracts;

namespace Platform.Modules.Posts.Telegram;

/// <summary>
/// The answer to a proposal of a channel's post (E19-10, FR-TG-4, ADR-0243). A proposal is the author's draft
/// (ADR-0242), so «Опубликовать» is the publication of the draft and «Пропустить» its deletion: whichever way the draft
/// is published or deleted — from the notification, from the editor or from «Черновики» — the relay row records the
/// answer and <see cref="TelegramPostProposalSettled"/> takes the notification away. A skipped row keeps its key «канал +
/// сообщение», so the relay and the history import never bring the post back.
/// </summary>
internal static class TelegramProposals
{
    /// <summary>
    /// Records the answer when <paramref name="post"/> is a proposal still waiting; does nothing for any other post. The
    /// caller saves the change.
    /// </summary>
    public static async Task SettleAsync(
        Post post,
        bool published,
        PostsDbContext db,
        IModuleOutbox<PostsDbContext> outbox,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (post.SourceChannel is not { } channel
            || !int.TryParse(post.SourceMessage, NumberStyles.Integer, CultureInfo.InvariantCulture, out var message))
        {
            return;
        }

        var row = await db.TelegramRelays.SingleOrDefaultAsync(
            r => r.Channel == channel && r.Message == message && r.PostId == post.Id && r.Status == TelegramRelayStatus.Proposed,
            ct);
        if (row is null)
        {
            return;
        }

        if (published)
        {
            row.Published(post.Id, now);
        }
        else
        {
            row.Declined(now);
        }

        await outbox.Publish(new TelegramPostProposalSettled(post.Id, row.AccountId, published, now), ct);
    }
}
