namespace Platform.Modules.Moderation.Contracts;

/// <summary>A text one account sent to many people in private messages (E13-09, ADR-0218).</summary>
/// <param name="SenderAccountId">Who sends it.</param>
/// <param name="Fingerprint">The fingerprint of the text (<see cref="IMessageSpam.Fingerprint"/>).</param>
/// <param name="Text">The text, as the refused message had it.</param>
/// <param name="Recipients">How many people got it before it was refused; who they are stays in the Messages module.</param>
/// <param name="FirstSentAt">When the first of them got it.</param>
/// <param name="LastSentAt">When the last of them got it.</param>
public sealed record MessageMailing(
    Guid SenderAccountId,
    string Fingerprint,
    string Text,
    int Recipients,
    DateTimeOffset FirstSentAt,
    DateTimeOffset LastSentAt);

/// <summary>
/// What the antispam of private messages (E13-09, ADR-0218) takes from the Moderation module: who is new, when two texts
/// are the same, and the moderators' queue. The Messages module counts the dialogs and the recipients itself and gives
/// away nothing of the correspondence but a mailing's own text.
/// </summary>
public interface IMessageSpam
{
    /// <summary>
    /// Whether the account is new, as for the premoderation of the first posts (ADR-0188): fewer of its posts passed than
    /// the setting of that rule asks; at least one is asked even when premoderation is off.
    /// </summary>
    Task<bool> IsNewAccountAsync(Guid accountId, CancellationToken cancellationToken);

    /// <summary>
    /// The fingerprint two texts share when the antispam takes them for the same (ADR-0172); <c>null</c> for a text not
    /// compared: a short one without a link, or one without words.
    /// </summary>
    string? Fingerprint(string text);

    /// <summary>
    /// Puts the mailing into the review queue, once: further attempts refresh the waiting item, and one already decided is
    /// not queued again until the text went to people anew.
    /// </summary>
    Task ReportMailingAsync(MessageMailing mailing, CancellationToken cancellationToken);
}
