using Microsoft.EntityFrameworkCore;
using Npgsql;
using Platform.Messaging;
using Platform.Modules.Comments.Contracts;
using Platform.Modules.Moderation.Contracts;

namespace Platform.Modules.Moderation;

/// <summary>
/// An appeal of a sanction of a post or a comment or of a ban (E15-21, ADR-0192, ADR-0225). An author files one per sanction or ban (a unique
/// index on <see cref="SubjectId"/>); a moderator other than the one who put it decides, once and for good.
/// </summary>
public sealed class Appeal
{
    private Appeal()
    {
    }

    public Guid Id { get; private set; }

    /// <summary>One of <see cref="AppealSubjects"/>.</summary>
    public string Subject { get; private set; } = string.Empty;

    /// <summary>The sanction or the ban appealed.</summary>
    public Guid SubjectId { get; private set; }

    /// <summary>The kind of the sanction or the ban.</summary>
    public string Kind { get; private set; } = string.Empty;

    /// <summary>The post of a sanction; <c>null</c> for a ban.</summary>
    public Guid? PostId { get; private set; }

    /// <summary>The comment of a sanction of a comment (E15-04b, ADR-0225); <c>null</c> for the rest.</summary>
    public Guid? CommentId { get; private set; }

    /// <summary>The code of the reason of the sanction or the ban.</summary>
    public string Reason { get; private set; } = string.Empty;

    /// <summary>Who appealed: the post's author or the banned account.</summary>
    public Guid AuthorAccountId { get; private set; }

    /// <summary>The moderator who put the sanction or the ban; they do not decide the appeal.</summary>
    public Guid SanctionedBy { get; private set; }

    /// <summary>The author's words.</summary>
    public string Text { get; private set; } = string.Empty;

    public DateTimeOffset FiledAt { get; private set; }

    /// <summary>One of <see cref="AppealOutcomes"/>; <c>null</c> while it waits.</summary>
    public string? Outcome { get; private set; }

    /// <summary>The deciding moderator's words to the author; <c>null</c> without any.</summary>
    public string? Answer { get; private set; }

    public Guid? DecidedBy { get; private set; }

    public DateTimeOffset? DecidedAt { get; private set; }

    public static Appeal Of(Sanction sanction, string text, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(sanction);
        return new()
        {
            Id = Guid.CreateVersion7(at),
            Subject = AppealSubjects.Sanction,
            SubjectId = sanction.Id,
            Kind = sanction.Kind,
            PostId = sanction.PostId,
            CommentId = sanction.CommentId,
            Reason = sanction.Reason,
            AuthorAccountId = sanction.AuthorAccountId,
            SanctionedBy = sanction.AppliedBy,
            Text = text,
            FiledAt = at,
        };
    }

    public static Appeal Of(Ban ban, string text, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(ban);
        return new()
        {
            Id = Guid.CreateVersion7(at),
            Subject = AppealSubjects.Ban,
            SubjectId = ban.Id,
            Kind = ban.Kind,
            Reason = ban.Reason,
            AuthorAccountId = ban.AccountId,
            SanctionedBy = ban.AppliedBy,
            Text = text,
            FiledAt = at,
        };
    }

    public void Decide(string outcome, string? answer, Guid by, DateTimeOffset at)
    {
        Outcome = outcome;
        Answer = answer;
        DecidedBy = by;
        DecidedAt = at;
    }
}

/// <summary>How filing or deciding an appeal ended.</summary>
public enum AppealOutcome
{
    Done,
    NotFound,
    NotAppealable,
    AlreadyFiled,
    OwnDecision,
    AlreadyDecided,
    Outranked,
    AppealNotFound,
}

/// <summary>
/// A sanction or a ban of the author that holds, with its appeal if one was filed: what the author's page of appeals
/// shows (E15-21, ADR-0192).
/// </summary>
public sealed record Appealable(
    string Subject,
    Guid SubjectId,
    string Kind,
    Guid? PostId,
    string Reason,
    string? Note,
    DateTimeOffset? Until,
    DateTimeOffset AppliedAt,
    Appeal? Appeal,
    Guid? CommentId = null,
    string? CommentText = null);

/// <summary>
/// The appeals of sanctions and bans (E15-21, ADR-0192). The author files one per sanction or ban that holds, a legal
/// block excepted; a moderator other than the one who put it decides. Overturning lifts the sanction or the ban in the
/// same transaction as the decision, its journal line and the event that tells the author the outcome.
/// </summary>
public sealed class Appeals(
    ModerationDbContext db,
    IModuleOutbox<ModerationDbContext> outbox,
    PostSanctions sanctions,
    CommentSanctions commentSanctions,
    ICommentModeration comments,
    AccountBans bans,
    Microsoft.Extensions.Caching.Distributed.IDistributedCache cache,
    TimeProvider time)
{
    /// <summary>The journal kind of a decided appeal; the action is approved (overturned) or rejected (upheld).</summary>
    public const string JournalKind = "appeal";

    /// <summary>The sanctions and bans of <paramref name="author"/> that hold, with their appeals, newest first.</summary>
    public async Task<IReadOnlyList<Appealable>> MineAsync(Guid author, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var held = await db.Sanctions.AsNoTracking()
            .Where(s => s.AuthorAccountId == author && s.LiftedAt == null && s.Kind != SanctionKinds.LegalBlock)
            .ToListAsync(ct);
        var banned = await db.Bans.AsNoTracking()
            .Where(b => b.AccountId == author && b.LiftedAt == null && (b.Until == null || b.Until > now))
            .ToListAsync(ct);
        var ids = held.Select(s => s.Id).Concat(banned.Select(b => b.Id)).ToList();
        var appeals = await db.Appeals.AsNoTracking().Where(a => ids.Contains(a.SubjectId)).ToListAsync(ct);
        var bySubject = appeals.ToDictionary(a => a.SubjectId);
        // Which comment it was: its author reads the text the sanction keeps from the others (ADR-0225).
        var texts = await CommentTextsAsync(held.Select(s => s.CommentId), ct);
        return
        [
            .. held.Select(s => new Appealable(
                    AppealSubjects.Sanction, s.Id, s.Kind, s.PostId, s.Reason, s.Note, null, s.AppliedAt,
                    bySubject.GetValueOrDefault(s.Id), s.CommentId, texts.GetValueOrDefault(s.CommentId ?? Guid.Empty)))
                .Concat(banned.Select(b => new Appealable(
                    AppealSubjects.Ban, b.Id, b.Kind, null, b.Reason, b.Note, b.Until, b.AppliedAt,
                    bySubject.GetValueOrDefault(b.Id))))
                .OrderByDescending(a => a.AppliedAt),
        ];
    }

    /// <summary>The texts of the comments the sanctions are on, for who decides and for the author (ADR-0225).</summary>
    public async Task<IReadOnlyDictionary<Guid, string>> CommentTextsAsync(
        IEnumerable<Guid?> commentIds, CancellationToken ct) =>
        (await comments.ReadAsync([.. commentIds.OfType<Guid>().Distinct()], ct))
            .ToDictionary(c => c.Key, c => c.Value.Text);

    /// <summary>Files the author's appeal of the sanction or the ban <paramref name="subjectId"/>.</summary>
    public async Task<(AppealOutcome Outcome, Appeal? Appeal)> FileAsync(
        Guid author, string subject, Guid subjectId, string text, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        Appeal appeal;
        if (subject == AppealSubjects.Sanction)
        {
            var sanction = await db.Sanctions.AsNoTracking()
                .SingleOrDefaultAsync(s => s.Id == subjectId && s.AuthorAccountId == author && s.LiftedAt == null, ct);
            if (sanction is null)
            {
                return (AppealOutcome.NotFound, null);
            }

            // A legal block answers a request of an authority, not a moderator's judgement (ADR-0191, ADR-0192).
            if (sanction.Kind == SanctionKinds.LegalBlock)
            {
                return (AppealOutcome.NotAppealable, null);
            }

            appeal = Appeal.Of(sanction, text, now);
        }
        else
        {
            var ban = await db.Bans.AsNoTracking()
                .SingleOrDefaultAsync(b => b.Id == subjectId && b.AccountId == author, ct);
            if (ban is null || !ban.HoldsAt(now))
            {
                return (AppealOutcome.NotFound, null);
            }

            appeal = Appeal.Of(ban, text, now);
        }

        db.Appeals.Add(appeal);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: ModerationDbContext.AppealSubjectIndex,
        })
        {
            return (AppealOutcome.AlreadyFiled, null);
        }

        return (AppealOutcome.Done, appeal);
    }

    /// <summary>
    /// The appeals that wait, oldest first, but those of the sanctions and bans <paramref name="moderator"/> put: they go
    /// to another moderator.
    /// </summary>
    public async Task<IReadOnlyList<Appeal>> PendingAsync(Guid moderator, int limit, CancellationToken ct) =>
        await db.Appeals.AsNoTracking()
            .Where(a => a.DecidedAt == null && a.SanctionedBy != moderator)
            .OrderBy(a => a.FiledAt)
            .Take(limit)
            .ToListAsync(ct);

    /// <summary>The sanction or the ban of each appeal, for the moderator to see what was decided.</summary>
    public async Task<IReadOnlyDictionary<Guid, (string? Note, DateTimeOffset? Until)>> SubjectsAsync(
        IReadOnlyCollection<Guid> subjectIds, CancellationToken ct)
    {
        var fromSanctions = await db.Sanctions.AsNoTracking()
            .Where(s => subjectIds.Contains(s.Id))
            .Select(s => new { s.Id, s.Note, Until = (DateTimeOffset?)null })
            .ToListAsync(ct);
        var fromBans = await db.Bans.AsNoTracking()
            .Where(b => subjectIds.Contains(b.Id))
            .Select(b => new { b.Id, b.Note, b.Until })
            .ToListAsync(ct);
        return fromSanctions.Concat(fromBans).ToDictionary(s => s.Id, s => (s.Note, s.Until));
    }

    /// <summary>
    /// Decides the appeal for good: <see cref="AppealOutcomes.Overturned"/> lifts the sanction or the ban if it still
    /// holds. The moderator who put it does not decide.
    /// </summary>
    public async Task<(AppealOutcome Outcome, Appeal? Appeal)> DecideAsync(
        Guid appealId, string outcome, string? answer, Guid moderator, CancellationToken ct)
    {
        // Read untracked: the decision is written by the guarded update below, not by the change tracker.
        var appeal = await db.Appeals.AsNoTracking().SingleOrDefaultAsync(a => a.Id == appealId, ct);
        if (appeal is null)
        {
            return (AppealOutcome.AppealNotFound, null);
        }

        if (appeal.SanctionedBy == moderator)
        {
            return (AppealOutcome.OwnDecision, null);
        }

        if (appeal.DecidedAt is not null)
        {
            return (AppealOutcome.AlreadyDecided, null);
        }

        var now = time.GetUtcNow();
        var overturned = outcome == AppealOutcomes.Overturned;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // The first decision wins: a second moderator deciding at the same time finds the appeal decided.
        var claimed = await db.Appeals
            .Where(a => a.Id == appealId && a.DecidedAt == null)
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(a => a.Outcome, outcome)
                    .SetProperty(a => a.Answer, answer)
                    .SetProperty(a => a.DecidedBy, moderator)
                    .SetProperty(a => a.DecidedAt, now),
                ct);
        if (claimed == 0)
        {
            return (AppealOutcome.AlreadyDecided, null);
        }

        appeal.Decide(outcome, answer, moderator, now);
        if (overturned && await LiftAsync(appeal, moderator, ct) == AppealOutcome.Outranked)
        {
            return (AppealOutcome.Outranked, null);
        }

        db.Journal.Add(JournalEntry.OfAppeal(appeal));
        await outbox.Publish(
            new AppealDecided(
                appeal.Id, appeal.AuthorAccountId, appeal.Subject, appeal.Kind, appeal.PostId, overturned, answer, now,
                appeal.CommentId),
            ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        if (overturned && appeal.Subject == AppealSubjects.Ban)
        {
            // Dropped again after the commit: a reader between the lift and the commit may have cached the old bans.
            await AccountRestrictions.ForgetAsync(cache, appeal.AuthorAccountId, ct);
        }

        return (AppealOutcome.Done, appeal);
    }

    // The sanction or the ban is lifted if it still holds: it may have been lifted or run out since the appeal.
    private async Task<AppealOutcome> LiftAsync(Appeal appeal, Guid moderator, CancellationToken ct)
    {
        if (appeal is { Subject: AppealSubjects.Sanction, CommentId: { } commentId })
        {
            if (await commentSanctions.HoldingAsync(commentId, appeal.Kind, ct) is { } held && held.Id == appeal.SubjectId)
            {
                await commentSanctions.LiftAsync(held, moderator, ct, notify: false);
            }

            return AppealOutcome.Done;
        }

        if (appeal.Subject == AppealSubjects.Sanction)
        {
            if (appeal.PostId is { } postId
                && await db.Sanctions.AnyAsync(s => s.Id == appeal.SubjectId && s.LiftedAt == null, ct))
            {
                await sanctions.LiftAsync(postId, appeal.Kind, moderator, ct, notify: false);
            }

            return AppealOutcome.Done;
        }

        if (!await db.Bans.AnyAsync(b => b.Id == appeal.SubjectId && b.LiftedAt == null, ct))
        {
            return AppealOutcome.Done;
        }

        return await bans.LiftAsync(appeal.AuthorAccountId, appeal.Kind, moderator, ct, notify: false) switch
        {
            BanOutcome.Outranked => AppealOutcome.Outranked,
            _ => AppealOutcome.Done,
        };
    }
}
