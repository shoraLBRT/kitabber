using Microsoft.EntityFrameworkCore;
using Platform.Modules.Comments.Contracts;
using Platform.Modules.Moderation.Contracts;

namespace Platform.Modules.Moderation;

/// <summary>How deciding an item of the review queue ended.</summary>
public enum ReviewOutcome
{
    Done,
    NotFound,
    AlreadyDecided,
}

/// <summary>
/// The review queue of the antispam (E15-08, ADR-0172), the core of the moderator's workplace (#162). Deciding an item
/// claims it in one statement, so two moderators never decide it twice, and writes a line of the journal in the same
/// transaction. «Одобрить» returns a post to the feeds without notifications (the feeds leave out only a pending post)
/// and shows a comment; «Отклонить» deletes a post by the sanction <c>deletion</c> for spam (its own journal line and
/// the author's notification) and deletes a comment softly.
/// </summary>
public sealed class AntispamReview(
    ModerationDbContext db, PostSanctions sanctions, ICommentModeration comments, TimeProvider time)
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

    private async Task<ReviewOutcome> DecideAsync(Guid id, string status, Guid moderator, CancellationToken ct)
    {
        var item = await db.ReviewItems.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id, ct);
        if (item is null)
        {
            return ReviewOutcome.NotFound;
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

            db.Journal.Add(JournalEntry.OfReview(
                item, status == ReviewStatuses.Approved ? JournalAction.Approved : JournalAction.Rejected, moderator, now));
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }

        // What the decision does to the content follows the claim: the post or the comment may have changed since,
        // and a step that no longer applies is skipped.
        switch (item.ContentKind, status)
        {
            case (SpamContentKinds.Comment, ReviewStatuses.Approved):
                await comments.ApproveAsync(item.ContentId, ct);
                break;
            case (SpamContentKinds.Comment, ReviewStatuses.Rejected):
                await comments.RejectAsync(item.ContentId, ct);
                break;
            case (SpamContentKinds.Post, ReviewStatuses.Rejected):
                await sanctions.PutAsync(item.ContentId, SanctionKinds.Deletion, "spam", null, moderator, ct);
                break;
        }

        return ReviewOutcome.Done;
    }
}
