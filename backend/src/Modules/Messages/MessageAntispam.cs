using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Platform.Http.Problems;
using Platform.Modules.Moderation.Contracts;

namespace Platform.Modules.Messages;

/// <summary>
/// The recipient got the text from the sender (E13-09, ADR-0218): its fingerprint, never the text. It outlives a changed or
/// deleted message, and goes once it is older than <see cref="MessageLimits.RepeatWindow"/>.
/// </summary>
public sealed class SentText
{
    public required Guid SenderAccountId { get; init; }

    /// <summary>The fingerprint of the text (<see cref="IMessageSpam.Fingerprint"/>).</summary>
    public required string Fingerprint { get; init; }

    public required Guid RecipientAccountId { get; init; }

    /// <summary>When they got it last.</summary>
    public required DateTimeOffset At { get; init; }
}

/// <summary>
/// The antispam of private messages (E13-09, FR-MSG, ADR-0218). A new account starts at most
/// <see cref="MessageLimits.NewDialogsPerDay"/> dialogs in 24 hours; an answer in a dialog the other person started is not
/// one. The same text goes to at most <see cref="MessageLimits.RepeatRecipients"/> people in the window, whoever sends it;
/// the next one is refused and the mailing goes to the moderators. Both are counted under <see cref="LockAsync"/>.
/// </summary>
public sealed class MessageAntispam(MessagesDbContext db, IMessageSpam spam, MessageLimits limits)
{
    /// <summary>The problem code of one more new dialog of a new account.</summary>
    public const string NewDialogsCode = "messages.new_dialogs_limit";

    /// <summary>The problem code of a text already sent to many people.</summary>
    public const string RepeatedTextCode = "messages.repeated_text";

    /// <summary>How many outdated rows one message clears at most.</summary>
    private const int _cleanupBatch = 100;

    /// <summary>
    /// What one account writes goes one after another until the transaction ends. It is taken before the lock of a dialog
    /// (<see cref="MessageActionEndpoints.LockAsync"/>), never after.
    /// </summary>
    public static Task<int> LockAsync(MessagesDbContext db, Guid sender, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var key = $"messages.sender:{sender:N}";
        return db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);
    }

    /// <summary>Whether the new dialogs of <paramref name="sender"/> are limited: the account is new.</summary>
    public async Task<bool> LimitsNewDialogsAsync(Guid sender, CancellationToken ct) =>
        limits.NewDialogsPerDay > 0 && await spam.IsNewAccountAsync(sender, ct);

    /// <summary>Whether <paramref name="sender"/> has started all the dialogs of 24 hours.</summary>
    public async Task<bool> NewDialogsSpentAsync(Guid sender, DateTimeOffset now, CancellationToken ct)
    {
        var since = now.AddDays(-1);
        return await db.Dialogs.CountAsync(d => d.StartedByAccountId == sender && d.CreatedAt > since, ct)
            >= limits.NewDialogsPerDay;
    }

    /// <summary>
    /// The mailing that <paramref name="text"/> to one more <paramref name="recipient"/> would go on with; <c>null</c> when
    /// it may go.
    /// </summary>
    public async Task<MessageMailing?> MailingAsync(
        Guid sender, Guid recipient, string text, DateTimeOffset now, CancellationToken ct)
    {
        if (limits.RepeatRecipients == 0 || spam.Fingerprint(text) is not { } fingerprint)
        {
            return null;
        }

        var since = now - limits.RepeatWindow;
        var sent = await db.SentTexts.AsNoTracking()
            .Where(t => t.SenderAccountId == sender && t.Fingerprint == fingerprint && t.At > since)
            .Select(t => new { t.RecipientAccountId, t.At })
            .ToListAsync(ct);
        return sent.Count < limits.RepeatRecipients || sent.Any(t => t.RecipientAccountId == recipient)
            ? null
            : new MessageMailing(sender, fingerprint, text, sent.Count, sent.Min(t => t.At), sent.Max(t => t.At));
    }

    /// <summary>Counts the text as sent to <paramref name="recipient"/>, and clears some of the outdated rows.</summary>
    public async Task RecordAsync(Guid sender, Guid recipient, string text, DateTimeOffset now, CancellationToken ct)
    {
        if (limits.RepeatRecipients == 0 || spam.Fingerprint(text) is not { } fingerprint)
        {
            return;
        }

        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO messages.sent_texts (sender_account_id, fingerprint, recipient_account_id, at)
            VALUES ({sender}, {fingerprint}, {recipient}, {now})
            ON CONFLICT (sender_account_id, fingerprint, recipient_account_id) DO UPDATE SET at = excluded.at
            """,
            ct);
        var cutoff = now - limits.RepeatWindow;
        // Rows another message clears at this moment are skipped, so two senders never wait for each other here.
        await db.Database.ExecuteSqlAsync(
            $"""
            DELETE FROM messages.sent_texts WHERE ctid = ANY (ARRAY(
                SELECT ctid FROM messages.sent_texts WHERE at <= {cutoff} LIMIT {_cleanupBatch} FOR UPDATE SKIP LOCKED))
            """,
            ct);
    }

    /// <summary>Tells the moderators of the mailing and refuses the message; nothing of it is kept in the dialogs.</summary>
    public async Task<IResult> RefuseAsync(MessageMailing mailing, CancellationToken ct)
    {
        await spam.ReportMailingAsync(mailing, ct);
        return ApiProblems.Forbidden(RepeatedTextCode, "This text was already sent to several people. Change it or write later.");
    }

    /// <summary>The refusal of one more new dialog.</summary>
    public static IResult TooManyNewDialogs() =>
        ApiProblems.Forbidden(NewDialogsCode, "Too many new dialogs in 24 hours. Try again later.");
}
