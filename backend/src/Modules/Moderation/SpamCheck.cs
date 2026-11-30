using Microsoft.EntityFrameworkCore;
using Npgsql;
using Platform.Modules.Moderation.Contracts;

namespace Platform.Modules.Moderation;

/// <summary>
/// The antispam (E15-08, ADR-0172) over the lists (<see cref="AntispamLists"/>) and the fingerprints of the schema
/// <c>moderation</c>. A list set to «reject» refuses the content; one set to «review» lets it through hidden to the queue, one set
/// to «flag» lets it through visible and queues it (#540, ADR-0181). The
/// same text of the same author in another content within <see cref="AntispamLimits.DuplicateWindow"/> is refused as a
/// duplicate; the same text of <see cref="AntispamLimits.CrossAuthorThreshold"/> different authors within
/// <see cref="AntispamLimits.CrossAuthorWindow"/> goes to review. Content let through leaves its fingerprint, content
/// sent to review its queue item, in one change.
/// </summary>
internal sealed class SpamCheck(
    ModerationDbContext db, AntispamLists lists, AntispamLimits limits, TimeProvider time) : ISpamCheck
{
    public async Task<SpamVerdict> CheckAsync(SpamCheckRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var ct = cancellationToken;
        var snapshot = await lists.SnapshotAsync(ct);
        var words = SpamText.Words(request.Text);
        // The stop lists, then the vocabulary filter (ADR-0173): one verdict by the strictest action matched.
        var matched = SpamText.Matches(snapshot, words, SpamText.Hosts(request.Text, request.Links))
            .Concat(SpamText.LexiconMatches(snapshot, request.Text)).ToList();
        if (matched.Any(m => snapshot.ActionOf(m.List) == SpamActions.Reject))
        {
            return new SpamVerdict(SpamVerdictKind.Reject, SpamVerdict.SpamRejectedCode, Reasons(matched));
        }

        var reasons = Reasons(matched);
        var now = time.GetUtcNow();
        var (hash, length) = SpamText.Fingerprint(words);
        // A guest (a comment the Telegram bridge carries over, ADR-0173) has no account to count repeats by.
        var checksRepeats = length >= limits.DuplicateMinLength && request.AuthorAccountId != SpamCheckRequest.GuestAuthor;
        var repeated = false;
        if (checksRepeats)
        {
            var since = now - limits.Kept;
            var earlier = await db.SpamFingerprints.AsNoTracking()
                .Where(f => f.Hash == hash && f.At >= since
                    && !(f.ContentKind == request.ContentKind && f.ContentId == request.ContentId))
                .Select(f => new { f.AuthorAccountId, f.At })
                .ToListAsync(ct);
            if (earlier.Any(f => f.AuthorAccountId == request.AuthorAccountId && f.At >= now - limits.DuplicateWindow))
            {
                return new SpamVerdict(SpamVerdictKind.Reject, SpamVerdict.DuplicateCode, ["duplicate"]);
            }

            var authors = earlier.Where(f => f.At >= now - limits.CrossAuthorWindow).Select(f => f.AuthorAccountId)
                .Append(request.AuthorAccountId).Distinct().Count();
            if (authors >= limits.CrossAuthorThreshold)
            {
                reasons = [.. reasons, $"duplicate: {authors} authors"];
                repeated = true;
            }
        }

        // Content goes hidden to review when a list set to «review» matched or many authors repeat it; when only lists
        // set to «flag» matched, it goes visible and is queued all the same (#540, ADR-0181).
        var queued = reasons.Count > 0;
        var held = repeated || matched.Any(m => snapshot.ActionOf(m.List) == SpamActions.Review);
        if (held && !request.MayHold)
        {
            return new SpamVerdict(SpamVerdictKind.Reject, SpamVerdict.SpamRejectedCode, reasons);
        }

        await RecordAsync(request, checksRepeats ? hash : null, queued ? reasons : null, held, now, ct);
        return !queued ? SpamVerdict.Clean
            : held ? new SpamVerdict(SpamVerdictKind.Review, null, reasons)
            : new SpamVerdict(SpamVerdictKind.Flag, null, reasons);
    }


    private static List<string> Reasons(IEnumerable<(string List, string Value)> matched) =>
        [.. matched.Select(m => $"{m.List}: {m.Value}").Distinct(StringComparer.Ordinal)];

    // The fingerprint of the content replaces its earlier one, old fingerprints go, and a content to review has one
    // pending item: a newer verdict refreshes it.
    private async Task RecordAsync(
        SpamCheckRequest request,
        string? hash,
        IReadOnlyList<string>? reasons,
        bool held,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (hash is not null)
        {
            var cutoff = now - limits.Kept;
            await db.SpamFingerprints
                .Where(f => f.At < cutoff || (f.ContentKind == request.ContentKind && f.ContentId == request.ContentId))
                .ExecuteDeleteAsync(ct);
            db.SpamFingerprints.Add(
                SpamFingerprint.Of(hash, request.AuthorAccountId, request.ContentKind, request.ContentId, now));
        }

        if (reasons is not null)
        {
            var pending = await db.ReviewItems.SingleOrDefaultAsync(
                i => i.ContentKind == request.ContentKind && i.ContentId == request.ContentId
                    && i.Status == ReviewStatuses.Pending,
                ct);
            if (pending is null)
            {
                db.ReviewItems.Add(ReviewItem.Pending(
                    request.ContentKind, request.ContentId, request.PostId, request.AuthorAccountId, request.Text, reasons,
                    held, now));
            }
            else
            {
                pending.Refresh(request.Text, reasons, held);
            }
        }

        if (!db.ChangeTracker.HasChanges())
        {
            return;
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: ModerationDbContext.PendingReviewIndex,
        })
        {
            // A parallel save of the same content queued it first: one pending item is enough.
            db.ChangeTracker.Clear();
            if (hash is not null)
            {
                db.SpamFingerprints.Add(
                    SpamFingerprint.Of(hash, request.AuthorAccountId, request.ContentKind, request.ContentId, now));
                await db.SaveChangesAsync(ct);
            }
        }
    }
}
