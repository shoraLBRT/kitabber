using Microsoft.EntityFrameworkCore;
using Npgsql;
using Platform.Messaging;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Comments.Contracts;
using Platform.Modules.Moderation.Contracts;
using Platform.Modules.Posts.Contracts;

namespace Platform.Modules.Moderation;

/// <summary>How putting or lifting a sanction of a comment ended.</summary>
public enum CommentSanctionOutcome
{
    Done,
    NotFound,
    Deleted,
    NotApplicable,
    AlreadyApplied,
    NotApplied,
}

/// <summary>
/// The sanctions of comments (E15-04b, ADR-0225), put and lifted as those of posts (<see cref="PostSanctions"/>): the
/// sanction, its journal line and the event that tells the author are one transaction of the schema <c>moderation</c>, and
/// the comment is changed through <see cref="ICommentModeration"/> before it commits. Two moderators at once meet the
/// unique index or the sanction already lifted: one wins.
/// </summary>
public sealed class CommentSanctions(
    ModerationDbContext db,
    IModuleOutbox<ModerationDbContext> outbox,
    ICommentModeration comments,
    IPostModeration posts,
    IBlogDirectory blogs,
    TimeProvider time)
{
    /// <summary>The most sanctions a list of a post gives, the newest.</summary>
    public const int ListLimit = 200;

    /// <summary>The topic of the post; <c>null</c> for a post in a personal blog or one that is gone.</summary>
    public async Task<Guid?> TopicOfAsync(Guid postId, CancellationToken ct) =>
        await posts.FindAsync(postId, ct) is { } post
        && (await blogs.FindAsync(post.BlogId, ct))?.Kind == BlogKind.Topic
            ? post.BlogId
            : null;

    /// <summary>
    /// Erases a guest comment on its author's request (E19-18, ADR-0256) and writes the line of the journal with
    /// <paramref name="note"/>, where the request came from. A repeat changes nothing and writes no line.
    /// </summary>
    public async Task<GuestErasure> EraseGuestAsync(
        Guid commentId, Guid postId, string note, Guid moderator, CancellationToken ct)
    {
        var outcome = await comments.EraseGuestAsync(commentId, ct);
        if (outcome == GuestErasure.Erased)
        {
            db.Journal.Add(JournalEntry.OfGuestErasure(commentId, postId, note, moderator, time.GetUtcNow()));
            await db.SaveChangesAsync(ct);
        }

        return outcome;
    }

    /// <summary>The comment as a moderator sees it; <c>null</c> when it is gone.</summary>
    public async Task<ModeratedComment?> FindAsync(Guid commentId, CancellationToken ct) =>
        (await comments.ReadAsync([commentId], ct)).GetValueOrDefault(commentId);

    /// <summary>The sanction <paramref name="kind"/> that holds on the comment; <c>null</c> when none does.</summary>
    public Task<Sanction?> HoldingAsync(Guid commentId, string kind, CancellationToken ct) =>
        db.Sanctions.AsNoTracking()
            .SingleOrDefaultAsync(s => s.CommentId == commentId && s.Kind == kind && s.LiftedAt == null, ct);

    /// <summary>
    /// The sanctions that hold on the comments of <paramref name="postId"/>, newest first, each with its comment; with
    /// <paramref name="topicId"/>, only those the moderators of that topic put. One whose comment is gone is left out.
    /// </summary>
    public async Task<IReadOnlyList<(Sanction Sanction, ModeratedComment Comment)>> OfPostAsync(
        Guid postId, Guid? topicId, CancellationToken ct)
    {
        var holding = await db.Sanctions.AsNoTracking()
            .Where(s => s.PostId == postId && s.CommentId != null && s.LiftedAt == null
                && (topicId == null || (s.ByTopicStaff && s.FromBlogId == topicId)))
            .OrderByDescending(s => s.AppliedAt)
            .Take(ListLimit)
            .ToListAsync(ct);
        var found = await comments.ReadAsync([.. holding.Select(s => s.CommentId!.Value).Distinct()], ct);
        return
        [
            .. holding
                .Where(s => found.TryGetValue(s.CommentId!.Value, out var comment) && !comment.Deleted)
                .Select(s => (s, found[s.CommentId!.Value])),
        ];
    }

    /// <summary>
    /// Puts <paramref name="kind"/> (one of <see cref="SanctionKinds.OfComments"/>) on the comment; the reason is checked
    /// first. <paramref name="byTopicStaff"/>: by the right of the post's topic, not of the platform.
    /// </summary>
    public async Task<(CommentSanctionOutcome Outcome, Sanction? Sanction)> PutAsync(
        ModeratedComment comment,
        string kind,
        string reason,
        string? note,
        Guid moderator,
        bool byTopicStaff,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(comment);
        if (await HoldingAsync(comment.Id, kind, ct) is not null)
        {
            return (CommentSanctionOutcome.AlreadyApplied, null);
        }

        if (comment.Deleted)
        {
            return (CommentSanctionOutcome.Deleted, null);
        }

        if (comment.Held)
        {
            return (CommentSanctionOutcome.NotApplicable, null);
        }

        var now = time.GetUtcNow();
        // A guest comment has no account to tell (FR-TG-6): its sanction names an empty one, as a topic without an owner.
        var sanction = Sanction.PutOnComment(
            comment.Id,
            comment.PostId,
            comment.AuthorAccountId ?? Guid.Empty,
            kind,
            reason,
            note,
            await TopicOfAsync(comment.PostId, ct),
            byTopicStaff,
            moderator,
            now);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        db.Sanctions.Add(sanction);
        db.Journal.Add(JournalEntry.Of(sanction, JournalAction.Applied, moderator, now));
        if (comment.AuthorAccountId is { } author)
        {
            var named = SanctionReasons.Find(reason);
            await outbox.Publish(
                new PostSanctioned(
                    sanction.Id, comment.PostId, author, kind, named?.Title ?? reason, note, now, named?.Rule, comment.Id),
                ct);
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: ModerationDbContext.HoldingCommentIndex,
        })
        {
            return (CommentSanctionOutcome.AlreadyApplied, null);
        }

        var changed = kind == SanctionKinds.CommentDeletion
            ? await comments.TakeDownAsync(comment.Id, ct)
            : await comments.HideThreadAsync(comment.Id, ct);
        if (!changed)
        {
            return (CommentSanctionOutcome.NotApplicable, null);
        }

        await transaction.CommitAsync(ct);
        await posts.RefreshFeedsAsync(ct);
        return (CommentSanctionOutcome.Done, sanction);
    }

    /// <summary>
    /// Lifts the sanction and undoes what it did. Inside a transaction already begun (an appeal overturned, ADR-0192) it
    /// joins it and does not commit; <paramref name="notify"/> <c>false</c> leaves the author's notification to the caller.
    /// The author is told only when something came back: what was deleted for good meanwhile stays deleted.
    /// </summary>
    public async Task<CommentSanctionOutcome> LiftAsync(
        Sanction sanction, Guid moderator, CancellationToken ct, bool notify = true)
    {
        ArgumentNullException.ThrowIfNull(sanction);
        var now = time.GetUtcNow();
        await using var transaction = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(ct)
            : null;
        // The first lift wins: a second moderator finds no sanction that holds.
        var lifted = await db.Sanctions
            .Where(s => s.Id == sanction.Id && s.LiftedAt == null)
            .ExecuteUpdateAsync(
                set => set.SetProperty(s => s.LiftedBy, moderator).SetProperty(s => s.LiftedAt, now), ct);
        if (lifted == 0)
        {
            return CommentSanctionOutcome.NotApplied;
        }

        var commentId = sanction.CommentId!.Value;
        db.Journal.Add(JournalEntry.Of(sanction, JournalAction.Lifted, moderator, now));
        await db.SaveChangesAsync(ct);
        var back = sanction.Kind == SanctionKinds.CommentDeletion
            ? await comments.GiveBackAsync(commentId, ct)
            : await comments.ShowThreadAsync(commentId, ct);
        await posts.RefreshFeedsAsync(ct);
        if (back && notify && sanction.AuthorAccountId != Guid.Empty)
        {
            await outbox.Publish(
                new PostSanctionLifted(
                    sanction.Id, sanction.PostId, sanction.AuthorAccountId, sanction.Kind, now, commentId),
                ct);
            await db.SaveChangesAsync(ct);
        }

        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
        }

        return CommentSanctionOutcome.Done;
    }
}
