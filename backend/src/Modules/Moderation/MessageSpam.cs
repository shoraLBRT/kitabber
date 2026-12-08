using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Platform.Modules.Moderation.Contracts;
using Platform.Modules.Posts.Contracts;

namespace Platform.Modules.Moderation;

/// <summary><see cref="IMessageSpam"/> over the review queue and the rules of the antispam (E13-09, ADR-0218).</summary>
public sealed class MessageSpam(
    ModerationDbContext db, IAuthorPosts posts, AntispamLimits limits, TimeProvider time) : IMessageSpam
{
    /// <summary>The reason of the item.</summary>
    public const string Reason = "mailing";

    public async Task<bool> IsNewAccountAsync(Guid accountId, CancellationToken cancellationToken)
    {
        var published = await posts.PublishedCountAsync(accountId, cancellationToken);
        var waiting = await db.ReviewItems.WaitingPostsAsync(accountId, null, cancellationToken);
        return published - waiting < Math.Max(1, limits.PremoderatedPosts);
    }

    public string? Fingerprint(string text) => FingerprintOf(text, limits.DuplicateMinLength);

    /// <summary>The rule without a database.</summary>
    public static string? FingerprintOf(string text, int minLength)
    {
        var words = SpamText.Words(text);
        var (hash, length) = SpamText.Fingerprint(words);
        return words.Count > 0 && (length >= minLength || HasLink(text)) ? hash : null;
    }

    // A short text is compared only for its link. A full stop without a space after it («Спасибо.Пока») reads as a domain
    // too, so of the Cyrillic endings only .рф is one.
    private static bool HasLink(string text) =>
        SpamText.Hosts(text, []).Any(h => h[(h.LastIndexOf('.') + 1)..] is var top
            && (top == "xn--p1ai" || !top.StartsWith("xn--", StringComparison.Ordinal)));

    public async Task ReportMailingAsync(MessageMailing mailing, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(mailing);
        var ct = cancellationToken;
        var now = time.GetUtcNow();
        var id = IdOf(mailing.SenderAccountId, mailing.Fingerprint);
        // Decided items of an earlier round, whose people all got the text before this one's, are another mailing.
        var items = await db.ReviewItems
            .Where(i => i.ContentKind == SpamContentKinds.Message && i.ContentId == id
                && (i.Status == ReviewStatuses.Pending || i.LastSentAt >= mailing.FirstSentAt))
            .ToListAsync(ct);
        if (items.Count == 0)
        {
            var item = ReviewItem.Pending(
                SpamContentKinds.Message, id, Guid.Empty, mailing.SenderAccountId, mailing.Text, [Reason], held: false, now);
            item.CountMailing(mailing);
            db.ReviewItems.Add(item);
        }
        else
        {
            items.Find(i => i.Status == ReviewStatuses.Pending)?.CountMailing(mailing);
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
            // Another attempt queued it at the same moment: one item is enough.
            db.ChangeTracker.Clear();
        }
    }

    // A mailing has no row of its own anywhere: its sender and text name it.
    private static Guid IdOf(Guid sender, string fingerprint) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes($"{sender:N}:{fingerprint}")).AsSpan(0, 16));
}
