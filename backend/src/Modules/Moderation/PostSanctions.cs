using Microsoft.EntityFrameworkCore;
using Npgsql;
using Platform.Messaging;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Moderation.Contracts;
using Platform.Modules.Posts.Contracts;

namespace Platform.Modules.Moderation;

/// <summary>How putting or lifting a sanction ended.</summary>
public enum SanctionOutcome
{
    Done,
    PostNotFound,
    PostDeleted,
    NotApplicable,
    NotInTopic,
    AlreadyApplied,
    NotApplied,
}

/// <summary>
/// The sanctions of posts (E15-04, ADR-0169). Putting one writes the sanction, its journal line and the event that tells
/// the author in one transaction of the schema <c>moderation</c>, then changes the post through
/// <see cref="IPostModeration"/> before the transaction commits: a post the change does not apply to rolls everything
/// back, and two moderators putting the same sanction at once meet the unique index — one wins, the other is told it is
/// already there. Lifting is the same in reverse and never fails on the post's side: the post may have changed since.
/// </summary>
public sealed class PostSanctions(
    ModerationDbContext db,
    IModuleOutbox<ModerationDbContext> outbox,
    IPostModeration posts,
    IBlogDirectory blogs,
    TimeProvider time)
{
    /// <summary>The sanctions that hold on <paramref name="postId"/>, oldest first.</summary>
    public async Task<IReadOnlyList<Sanction>> HoldingAsync(Guid postId, CancellationToken ct) =>
        await db.Sanctions.AsNoTracking()
            .Where(s => s.PostId == postId && s.CommentId == null && s.LiftedAt == null)
            .OrderBy(s => s.AppliedAt)
            .ToListAsync(ct);

    /// <summary>
    /// Puts the sanction <paramref name="kind"/> (a reversible one, or a legal block with its <paramref name="ground"/>)
    /// on the post; the reason is checked first.
    /// </summary>
    public async Task<(SanctionOutcome Outcome, Sanction? Sanction)> PutAsync(
        Guid postId, string kind, string reason, string? note, Guid moderator, CancellationToken ct,
        LegalGround? ground = null)
    {
        var post = await posts.FindAsync(postId, ct);
        if (post is null)
        {
            return (SanctionOutcome.PostNotFound, null);
        }

        if (post.Deleted)
        {
            return (SanctionOutcome.PostDeleted, null);
        }

        Guid? personalBlog = null;
        switch (kind)
        {
            case SanctionKinds.FeedExclusion when !post.Published:
            case SanctionKinds.Unpublishing when !post.Published || post.IsRepost:
                return (SanctionOutcome.NotApplicable, null);
            case SanctionKinds.TopicRemoval:
                if ((await blogs.FindAsync(post.BlogId, ct))?.Kind != BlogKind.Topic)
                {
                    return (SanctionOutcome.NotInTopic, null);
                }

                personalBlog = (await blogs.EnsurePersonalBlogAsync(post.AuthorAccountId, ct)).Id;
                break;
        }

        if (await db.Sanctions.AnyAsync(s => s.PostId == postId && s.Kind == kind && s.LiftedAt == null, ct))
        {
            return (SanctionOutcome.AlreadyApplied, null);
        }

        var now = time.GetUtcNow();
        var sanction = Sanction.Put(
            postId,
            post.AuthorAccountId,
            kind,
            reason,
            note,
            kind == SanctionKinds.TopicRemoval ? post.BlogId : null,
            moderator,
            now,
            ground);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        db.Sanctions.Add(sanction);
        db.Journal.Add(JournalEntry.Of(sanction, JournalAction.Applied, moderator, now));
        await outbox.Publish(
            new PostSanctioned(
                sanction.Id, postId, post.AuthorAccountId, kind, TitleOf(reason), AuthorNote(note, ground), now,
                RuleOf(reason)),
            ct);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: ModerationDbContext.HoldingIndex,
        })
        {
            return (SanctionOutcome.AlreadyApplied, null);
        }

        var changed = kind switch
        {
            SanctionKinds.Unpublishing => await posts.HoldAsync(postId, ct),
            SanctionKinds.Deletion => await posts.DeleteAsync(postId, ct),
            SanctionKinds.TopicRemoval => await posts.MoveAsync(postId, personalBlog!.Value, post.BlogId, ct),
            // The feeds leave it out by the sanction itself (ModerationFeedExclusions), and a legal block is answered by
            // the Posts module through ILegalBlocks (ADR-0191): the post does not change.
            _ => true,
        };
        if (!changed)
        {
            return (SanctionOutcome.NotApplicable, null);
        }

        await transaction.CommitAsync(ct);
        return (SanctionOutcome.Done, sanction);
    }

    /// <summary>
    /// Lifts the sanction <paramref name="kind"/> that holds on the post and undoes what it did. Inside a transaction
    /// already begun (an appeal overturned, ADR-0192) it joins it and does not commit; <paramref name="notify"/>
    /// <c>false</c> leaves the author's notification to the caller.
    /// </summary>
    public async Task<SanctionOutcome> LiftAsync(
        Guid postId, string kind, Guid moderator, CancellationToken ct, bool notify = true)
    {
        var sanction = await db.Sanctions
            .SingleOrDefaultAsync(s => s.PostId == postId && s.Kind == kind && s.LiftedAt == null, ct);
        if (sanction is null)
        {
            return SanctionOutcome.NotApplied;
        }

        var now = time.GetUtcNow();
        await using var transaction = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(ct)
            : null;
        sanction.Lift(moderator, now);
        db.Journal.Add(JournalEntry.Of(sanction, JournalAction.Lifted, moderator, now));
        if (notify)
        {
            await outbox.Publish(new PostSanctionLifted(sanction.Id, postId, sanction.AuthorAccountId, kind, now), ct);
        }

        await db.SaveChangesAsync(ct);
        switch (kind)
        {
            case SanctionKinds.Unpublishing:
                await posts.ReleaseAsync(postId, ct);
                break;
            case SanctionKinds.Deletion:
                await posts.RestoreAsync(postId, ct);
                break;
            case SanctionKinds.TopicRemoval:
                await MoveBackAsync(postId, sanction.FromBlogId, ct);
                break;
        }

        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
        }

        return SanctionOutcome.Done;
    }

    /// <summary>
    /// Pins the published post at the top of its topic (<paramref name="pinned"/> <c>true</c>), taking the pin off the
    /// one pinned there before, or takes its pin off (E11-09, ADR-0186). The journal line and the change of the post are
    /// saved in one transaction, as a sanction is; a post already as asked is left alone and journaled once.
    /// </summary>
    public async Task<SanctionOutcome> PinInTopicAsync(Guid postId, bool pinned, Guid moderator, CancellationToken ct)
    {
        var post = await posts.FindAsync(postId, ct);
        if (post is null)
        {
            return SanctionOutcome.PostNotFound;
        }

        if (post.Deleted)
        {
            return SanctionOutcome.PostDeleted;
        }

        if ((await blogs.FindAsync(post.BlogId, ct))?.Kind != BlogKind.Topic)
        {
            return SanctionOutcome.NotInTopic;
        }

        if (pinned && !post.Published)
        {
            return SanctionOutcome.NotApplicable;
        }

        if (post.Pinned == pinned)
        {
            return SanctionOutcome.Done;
        }

        var now = time.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        db.Journal.Add(JournalEntry.OfTopicPin(post.Id, post.AuthorAccountId, post.BlogId, pinned, moderator, now));
        await db.SaveChangesAsync(ct);
        if (!await posts.PinAsync(postId, pinned, ct))
        {
            return SanctionOutcome.NotApplicable;
        }

        await transaction.CommitAsync(ct);
        return SanctionOutcome.Done;
    }

    /// <summary>
    /// Marks the post a material of the platform (<paramref name="editorial"/> <c>true</c>) or takes the mark off
    /// (E07-14, ADR-0194). The journal line and the change of the post are saved in one transaction; a post already as
    /// asked is left alone and journaled once. Deleted posts and reposts are not marked.
    /// </summary>
    public Task<SanctionOutcome> MarkEditorialAsync(Guid postId, bool editorial, Guid editor, CancellationToken ct) =>
        EditorialChangeAsync(
            postId,
            editorial,
            editor,
            JournalEntry.EditorialKind,
            post => post.Editorial,
            post => !post.IsRepost,
            () => posts.MarkEditorialAsync(postId, editorial, ct),
            ct);

    /// <summary>
    /// Pins the published post at the top of the main feeds (<paramref name="pinned"/> <c>true</c>), taking the pin off
    /// the one pinned there before, or takes its pin off (E07-14, ADR-0194); journaled as <see cref="PinInTopicAsync"/>.
    /// </summary>
    public Task<SanctionOutcome> PinOnHomeAsync(Guid postId, bool pinned, Guid editor, CancellationToken ct) =>
        EditorialChangeAsync(
            postId,
            pinned,
            editor,
            JournalEntry.HomePinKind,
            post => post.HomePinned,
            post => post.Published && !post.IsRepost,
            () => posts.PinOnHomeAsync(postId, pinned, ct),
            ct);

    /// <summary>
    /// Puts the warning <paramref name="warning"/> over the post, replacing the one there, or takes it off (<c>null</c>)
    /// (E15-06, ADR-0198); a change is journaled in the same transaction, a repeat of the same text is not.
    /// </summary>
    public async Task<SanctionOutcome> WarnAsync(Guid postId, string? warning, Guid moderator, CancellationToken ct)
    {
        var post = await posts.FindAsync(postId, ct);
        if (post is null)
        {
            return SanctionOutcome.PostNotFound;
        }

        if (post.Deleted)
        {
            return SanctionOutcome.PostDeleted;
        }

        if (post.Warning == warning)
        {
            return SanctionOutcome.Done;
        }

        if (warning is not null && post.IsRepost)
        {
            return SanctionOutcome.NotApplicable;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        db.Journal.Add(JournalEntry.OfWarning(post.Id, post.AuthorAccountId, warning, moderator, time.GetUtcNow()));
        await db.SaveChangesAsync(ct);
        if (!await posts.WarnAsync(postId, warning, ct))
        {
            return SanctionOutcome.NotApplicable;
        }

        await transaction.CommitAsync(ct);
        return SanctionOutcome.Done;
    }

    private async Task<SanctionOutcome> EditorialChangeAsync(
        Guid postId,
        bool on,
        Guid editor,
        string kind,
        Func<ModeratedPost, bool> isOn,
        Func<ModeratedPost, bool> applies,
        Func<Task<bool>> change,
        CancellationToken ct)
    {
        var post = await posts.FindAsync(postId, ct);
        if (post is null)
        {
            return SanctionOutcome.PostNotFound;
        }

        if (post.Deleted)
        {
            return SanctionOutcome.PostDeleted;
        }

        if (isOn(post) == on)
        {
            return SanctionOutcome.Done;
        }

        if (on && !applies(post))
        {
            return SanctionOutcome.NotApplicable;
        }

        var now = time.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        db.Journal.Add(JournalEntry.OfEditorial(kind, post.Id, post.AuthorAccountId, on, editor, now));
        await db.SaveChangesAsync(ct);
        if (!await change())
        {
            return SanctionOutcome.NotApplicable;
        }

        await transaction.CommitAsync(ct);
        return SanctionOutcome.Done;
    }

    /// <summary>
    /// Erases the post for good (an admin's right): the sanctions that hold on it end with it, the journal keeps the
    /// purge, and the author is told.
    /// </summary>
    public async Task<SanctionOutcome> PurgeAsync(
        Guid postId, string reason, string? note, Guid admin, CancellationToken ct)
    {
        var post = await posts.FindAsync(postId, ct);
        if (post is null)
        {
            return SanctionOutcome.PostNotFound;
        }

        var now = time.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        foreach (var holding in await db.Sanctions.Where(s => s.PostId == postId && s.LiftedAt == null).ToListAsync(ct))
        {
            // Nothing is left to lift: the sanction ends with the post, without a notification of its own.
            holding.Lift(admin, now);
        }

        db.Journal.Add(JournalEntry.OfPurge(postId, post.AuthorAccountId, reason, note, admin, now));
        await outbox.Publish(
            new PostSanctioned(
                Guid.CreateVersion7(now),
                postId,
                post.AuthorAccountId,
                SanctionKinds.Purge,
                TitleOf(reason),
                note,
                now,
                RuleOf(reason)),
            ct);
        await db.SaveChangesAsync(ct);
        await posts.PurgeAsync(postId, ct);
        await transaction.CommitAsync(ct);
        return SanctionOutcome.Done;
    }

    /// <summary>
    /// The newest lines of the journal, of one post, of one account (as an author, banned or a topic's owner), of one
    /// topic (ADR-0176) or of all.
    /// </summary>
    public Task<IReadOnlyList<JournalEntry>> JournalAsync(
        Guid? postId, Guid? accountId, int limit, CancellationToken ct, Guid? topicId = null) =>
        JournalAsync(new JournalFilter(PostId: postId, AccountId: accountId, TopicId: topicId, Limit: limit), ct);

    /// <summary>The lines of the journal a filter asks for, newest first (E15-13, ADR-0189).</summary>
    public Task<IReadOnlyList<JournalEntry>> JournalAsync(JournalFilter filter, CancellationToken ct) =>
        JournalSearch.ReadAsync(db, filter, ct);

    /// <summary>The legal blocks that hold (E15-07, ADR-0191), newest first.</summary>
    public async Task<IReadOnlyList<Sanction>> LegalBlocksAsync(int limit, CancellationToken ct) =>
        await db.Sanctions.AsNoTracking()
            .Where(s => s.Kind == SanctionKinds.LegalBlock && s.LiftedAt == null)
            .OrderByDescending(s => s.AppliedAt)
            .Take(limit)
            .ToListAsync(ct);

    // The author of a blocked post learns the ground (ADR-0191): who asked and the document, then the moderator's words,
    // within the length of a note the notification keeps.
    private static string? AuthorNote(string? note, LegalGround? ground)
    {
        if (ground is null)
        {
            return note;
        }

        var text = $"Требование: {ground.Authority}, {ground.Document}." + (note is null ? string.Empty : " " + note);
        return text.Length > ModerationDbContext.NoteMaxLength ? text[..ModerationDbContext.NoteMaxLength] : text;
    }

    private static string TitleOf(string reason) => SanctionReasons.Find(reason)?.Title ?? reason;

    private static string? RuleOf(string reason) => SanctionReasons.Find(reason)?.Rule;

    // Back into the topic it was removed from; a topic that is gone meanwhile leaves the post where it is, unbarred.
    private async Task MoveBackAsync(Guid postId, Guid? topicId, CancellationToken ct)
    {
        if (await posts.FindAsync(postId, ct) is not { } post)
        {
            return;
        }

        var topic = topicId is { } id ? await blogs.FindAsync(id, ct) : null;
        await posts.MoveAsync(postId, topic?.Kind == BlogKind.Topic ? topic.Id : post.BlogId, null, ct);
    }
}
