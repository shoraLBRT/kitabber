using Microsoft.EntityFrameworkCore;
using Platform.Messaging;
using Platform.Modules.Comments.Contracts;
using Platform.Modules.Media.Contracts;
using Platform.Modules.Moderation.Contracts;

namespace Platform.Modules.Moderation;

/// <summary>How deciding an item of the review queue ended.</summary>
public enum ReviewOutcome
{
    Done,
    NotFound,
    AlreadyDecided,

    /// <summary>
    /// The decision does not apply to the item: «Скрыть» of a comment only flagged (#540, ADR-0181), which is visible
    /// and may have replies, so it is deleted instead; «Скрыть» of an image (E15-19, ADR-0187), which is already hidden,
    /// or of a mailing in private messages (E13-09, ADR-0218), where there is nothing to hide.
    /// </summary>
    NotApplicable,
}

/// <summary>The pace of the review queue (#162, ADR-0177).</summary>
/// <param name="Pending">The items waiting now.</param>
/// <param name="OldestPendingAt">When the oldest of them was queued; <c>null</c> when none waits.</param>
/// <param name="Days">The window of the decided items, in days.</param>
/// <param name="Decided">The items decided in the window.</param>
/// <param name="AverageDecisionSeconds">
/// The average time from queueing to the decision of those items, in whole seconds; <c>null</c> when none was decided.
/// </param>
public sealed record ReviewStats(
    int Pending, DateTimeOffset? OldestPendingAt, int Days, int Decided, long? AverageDecisionSeconds)
{
    /// <summary>The average of <paramref name="durations"/> in whole seconds, rounded; <c>null</c> for none.</summary>
    public static long? Average(IEnumerable<TimeSpan> durations)
    {
        ArgumentNullException.ThrowIfNull(durations);
        var seconds = durations.Select(d => Math.Max(0, d.TotalSeconds)).ToList();
        return seconds.Count == 0 ? null : (long)Math.Round(seconds.Average(), MidpointRounding.AwayFromZero);
    }
}

/// <summary>
/// The review queue of the antispam (E15-08, ADR-0172), the core of the moderator's workplace (#162). Deciding an item
/// claims it in one statement, so two moderators never decide it twice, and writes a line of the journal in the same
/// transaction. «Одобрить» returns a post to the feeds without notifications (the feeds leave out only a pending post)
/// and shows a comment; «Отклонить» deletes a post by the sanction <c>deletion</c> for spam (its own journal line and
/// the author's notification) and deletes a comment softly.
/// <para>
/// An item of content only flagged (#540, ADR-0181) waits visible: «Одобрить» just closes it, «Отклонить» deletes the
/// post the same way and the visible comment as a moderator, and «Скрыть» applies to a post only.
/// </para>
/// <para>
/// A comment or an image taken off («Отклонить», or «Скрыть» of a held comment) tells its author through
/// <see cref="ContentRejected"/> in the same transaction (E15-16, ADR-0190), with the reason of the journal line; a post
/// is told by its sanction.
/// </para>
/// <para>
/// A mailing in private messages (E13-09, ADR-0218) is already refused: the decision only closes the item and says in the
/// journal whether it was spam. The messages sent before stay, no one is notified, and a ban is the moderator's own step.
/// </para>
/// </summary>
public sealed class AntispamReview(
    ModerationDbContext db,
    IModuleOutbox<ModerationDbContext> outbox,
    PostSanctions sanctions,
    ICommentModeration comments,
    IMediaModeration media,
    TimeProvider time)
{
    /// <summary>
    /// The items of <paramref name="status"/> after <paramref name="after"/> (the moment and the id of the last item of
    /// the previous page), at most <paramref name="count"/>: the pending ones oldest first by the time they were queued,
    /// the decided ones newest first by the time they were decided.
    /// </summary>
    public async Task<IReadOnlyList<ReviewItem>> ListAsync(
        string status, (DateTimeOffset At, Guid Id)? after, int count, CancellationToken ct)
    {
        var items = db.ReviewItems.AsNoTracking().Where(i => i.Status == status);
        if (status == ReviewStatuses.Pending)
        {
            if (after is var (at, id))
            {
                items = items.Where(i => i.CreatedAt > at || (i.CreatedAt == at && i.Id.CompareTo(id) > 0));
            }

            items = items.OrderBy(i => i.CreatedAt).ThenBy(i => i.Id);
        }
        else
        {
            if (after is var (at, id))
            {
                items = items.Where(i => i.DecidedAt < at || (i.DecidedAt == at && i.Id.CompareTo(id) < 0));
            }

            items = items.OrderByDescending(i => i.DecidedAt).ThenByDescending(i => i.Id);
        }

        return await items.Take(count).ToListAsync(ct);
    }

    public Task<ReviewOutcome> ApproveAsync(Guid id, Guid moderator, CancellationToken ct) =>
        DecideAsync(id, ReviewStatuses.Approved, moderator, ct);

    public Task<ReviewOutcome> RejectAsync(Guid id, Guid moderator, CancellationToken ct) =>
        DecideAsync(id, ReviewStatuses.Rejected, moderator, ct);

    /// <summary>
    /// «Скрыть» (#162, ADR-0177): a post is taken off by the sanction <c>unpublishing</c> for spam (the author's draft
    /// again, lifted from the post's sanctions); a comment stays held, hidden from every read but not deleted.
    /// </summary>
    public Task<ReviewOutcome> HideAsync(Guid id, Guid moderator, CancellationToken ct) =>
        DecideAsync(id, ReviewStatuses.Hidden, moderator, ct);

    /// <summary>
    /// «Вернуть» (#620, ADR-0274): undoes «Скрыть» of a held comment. The item becomes <c>approved</c> by
    /// <paramref name="moderator"/> now, the journal gets a line <c>lifted</c>, and the comment is shown as an approval
    /// shows it. Its author is told it came back (<see cref="PostSanctionLifted"/>, keyed by the item) only when it did:
    /// a reply whose comment went meanwhile, or a comment deleted for good, stays gone, as a lifted sanction does
    /// (ADR-0225). Anything else, a hidden post (lifted from its sanctions) or a pending or otherwise decided item, is
    /// <see cref="ReviewOutcome.NotApplicable"/>; of two moderators at once one returns it.
    /// </summary>
    public async Task<ReviewOutcome> RestoreAsync(Guid id, Guid moderator, CancellationToken ct)
    {
        var item = await db.ReviewItems.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id, ct);
        if (item is null)
        {
            return ReviewOutcome.NotFound;
        }

        if (item is not { ContentKind: SpamContentKinds.Comment, Held: true, Status: ReviewStatuses.Hidden })
        {
            return ReviewOutcome.NotApplicable;
        }

        var now = time.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var claimed = await db.ReviewItems
            .Where(i => i.Id == id && i.Status == ReviewStatuses.Hidden)
            .ExecuteUpdateAsync(
                set => set.SetProperty(i => i.Status, ReviewStatuses.Approved)
                    .SetProperty(i => i.DecidedBy, moderator)
                    .SetProperty(i => i.DecidedAt, now),
                ct);
        if (claimed == 0)
        {
            return ReviewOutcome.AlreadyDecided;
        }

        db.Journal.Add(JournalEntry.OfReview(item, JournalAction.Lifted, moderator, now));
        await db.SaveChangesAsync(ct);
        var back = await comments.ApproveAsync(item.ContentId, ct);
        if (back && item.AuthorAccountId != SpamCheckRequest.GuestAuthor)
        {
            await outbox.Publish(
                new PostSanctionLifted(
                    item.Id, item.PostId, item.AuthorAccountId, SanctionKinds.CommentDeletion, now, item.ContentId),
                ct);
            await db.SaveChangesAsync(ct);
        }

        await transaction.CommitAsync(ct);
        return ReviewOutcome.Done;
    }

    /// <summary>The item of <paramref name="id"/>, decided or not; <c>null</c> when there is none.</summary>
    public Task<ReviewItem?> FindAsync(Guid id, CancellationToken ct) =>
        db.ReviewItems.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id, ct);

    /// <summary>
    /// How the earlier items of <paramref name="author"/> were decided, by status, leaving out <paramref name="except"/>
    /// (the item on the screen): the author's history in the queue.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, int>> TallyAsync(Guid author, Guid except, CancellationToken ct)
    {
        var counts = await db.ReviewItems.AsNoTracking()
            .Where(i => i.AuthorAccountId == author && i.Id != except && i.Status != ReviewStatuses.Pending)
            .GroupBy(i => i.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToListAsync(ct);
        return ReviewStatuses.Decided.ToDictionary(
            s => s, s => counts.FirstOrDefault(c => c.Status == s)?.Count ?? 0, StringComparer.Ordinal);
    }

    /// <summary>
    /// The pace of the queue (#162, ADR-0177): what is pending now and since when, and the items decided in the last
    /// <paramref name="days"/> days with the average time from queueing to the decision.
    /// </summary>
    public async Task<ReviewStats> StatsAsync(int days, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var since = now.AddDays(-days);
        var pending = await db.ReviewItems.AsNoTracking().Where(i => i.Status == ReviewStatuses.Pending)
            .GroupBy(_ => 1)
            .Select(g => new { Count = g.Count(), Oldest = g.Min(i => i.CreatedAt) })
            .SingleOrDefaultAsync(ct);
        var decided = await db.ReviewItems.AsNoTracking()
            .Where(i => i.Status != ReviewStatuses.Pending && i.DecidedAt >= since)
            .Select(i => new { i.CreatedAt, DecidedAt = i.DecidedAt!.Value })
            .ToListAsync(ct);
        return new ReviewStats(
            pending?.Count ?? 0,
            pending?.Oldest,
            days,
            decided.Count,
            ReviewStats.Average(decided.Select(d => d.DecidedAt - d.CreatedAt)));
    }

    /// <summary>
    /// The reason of content the review queue takes off (<see cref="SanctionReasons"/>): <c>explicit</c> for an image the
    /// classifier held (E15-19, ADR-0187), <c>spam</c> for the rest — the queue is the antispam's.
    /// </summary>
    public static string ReasonOf(string contentKind) =>
        contentKind == SpamContentKinds.Image ? "explicit" : "spam";

    private async Task<ReviewOutcome> DecideAsync(Guid id, string status, Guid moderator, CancellationToken ct)
    {
        var item = await db.ReviewItems.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id, ct);
        if (item is null)
        {
            return ReviewOutcome.NotFound;
        }

        if (status == ReviewStatuses.Hidden
            && ((item.ContentKind == SpamContentKinds.Comment && !item.Held)
                || item.ContentKind is SpamContentKinds.Image or SpamContentKinds.Message))
        {
            return item.Status == ReviewStatuses.Pending ? ReviewOutcome.NotApplicable : ReviewOutcome.AlreadyDecided;
        }

        var now = time.GetUtcNow();
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            var claimed = await db.ReviewItems
                .Where(i => i.Id == id && i.Status == ReviewStatuses.Pending)
                .ExecuteUpdateAsync(
                    set => set.SetProperty(i => i.Status, status)
                        .SetProperty(i => i.DecidedBy, moderator)
                        .SetProperty(i => i.DecidedAt, now),
                    ct);
            if (claimed == 0)
            {
                return ReviewOutcome.AlreadyDecided;
            }

            var action = status switch
            {
                ReviewStatuses.Approved => JournalAction.Approved,
                ReviewStatuses.Hidden => JournalAction.Hidden,
                _ => JournalAction.Rejected,
            };
            db.Journal.Add(JournalEntry.OfReview(item, action, moderator, now));
            if (action != JournalAction.Approved
                && item.ContentKind is (SpamContentKinds.Comment or SpamContentKinds.Image))
            {
                var reason = SanctionReasons.Find(ReasonOf(item.ContentKind));
                var comment = item.ContentKind == SpamContentKinds.Comment;
                await outbox.Publish(
                    new ContentRejected(
                        item.Id,
                        item.AuthorAccountId,
                        item.ContentKind,
                        comment ? item.PostId : null,
                        comment ? item.ContentId : null,
                        reason?.Title ?? string.Empty,
                        reason?.Rule,
                        now),
                    ct);
            }

            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }

        // What the decision does to the content follows the claim: the post or the comment may have changed since,
        // and a step that no longer applies is skipped. Approving a flagged item leaves its visible content as it is.
        switch (item.ContentKind, status)
        {
            case (SpamContentKinds.Comment, ReviewStatuses.Approved) when item.Held:
                await comments.ApproveAsync(item.ContentId, ct);
                break;
            case (SpamContentKinds.Comment, ReviewStatuses.Rejected) when item.Held:
                await comments.RejectAsync(item.ContentId, ct);
                break;
            case (SpamContentKinds.Comment, ReviewStatuses.Rejected):
                await comments.DeleteAsync(item.ContentId, ct);
                break;
            case (SpamContentKinds.Post, ReviewStatuses.Rejected):
                await sanctions.PutAsync(item.ContentId, SanctionKinds.Deletion, "spam", null, moderator, ct);
                break;
            case (SpamContentKinds.Image, ReviewStatuses.Approved):
                await media.ApproveImageAsync(item.ContentId, ct);
                break;
            case (SpamContentKinds.Image, ReviewStatuses.Rejected):
                await media.RejectImageAsync(item.ContentId, ct);
                break;
            case (SpamContentKinds.Post, ReviewStatuses.Hidden):
                await sanctions.PutAsync(item.ContentId, SanctionKinds.Unpublishing, "spam", null, moderator, ct);
                break;
        }

        return ReviewOutcome.Done;
    }
}

/// <summary>What the rules of the antispam ask the review queue.</summary>
internal static class ReviewItemQueries
{
    /// <summary>
    /// How many posts of <paramref name="author"/> wait hidden in the queue, but for <paramref name="except"/>: published
    /// as they are, they have not passed yet, so they do not count to tell a new account (ADR-0188, ADR-0218).
    /// </summary>
    public static Task<int> WaitingPostsAsync(
        this IQueryable<ReviewItem> items, Guid author, Guid? except, CancellationToken ct) =>
        items.AsNoTracking()
            .Where(i => i.ContentKind == SpamContentKinds.Post && i.AuthorAccountId == author
                && i.ContentId != except && i.Status == ReviewStatuses.Pending && i.Held)
            .Select(i => i.ContentId)
            .Distinct()
            .CountAsync(ct);
}
