namespace Platform.Modules.Identity.Contracts;

/// <summary>
/// A rendered letter to an account (E12-07, ADR-0213): the module that writes it knows only the account_id (FR-ID-1), and
/// the Identity module finds the address at the moment of delivery. An account without a confirmed address, frozen or
/// waiting for its erasure gets nothing. Only <see cref="Id"/> and <see cref="Template"/> may be logged.
/// </summary>
/// <param name="Id">Unique per letter; its Message-ID, so a retried delivery is the same letter.</param>
/// <param name="AccountId">Who it is for.</param>
/// <param name="Template">The template it was rendered from, for logs.</param>
/// <param name="Subject">The subject.</param>
/// <param name="TextBody">The plain text.</param>
/// <param name="HtmlBody">The HTML.</param>
/// <param name="UnsubscribeUrl">
/// The address that unsubscribes without a sign-in, for the headers of the letter (E12-08, ADR-0214); <c>null</c> in a
/// message queued before E12-08, which is delivered without them.
/// </param>
public sealed record SendAccountEmail(
    Guid Id, Guid AccountId, string Template, string Subject, string TextBody, string HtmlBody, string? UnsubscribeUrl = null);

/// <summary>
/// Whether a letter would reach an account, for the workers host (E12-07, ADR-0213). The address itself never leaves the
/// Identity module: a letter is sent with <see cref="SendAccountEmail"/>.
/// </summary>
public interface IAccountMail
{
    /// <summary>
    /// The accounts among <paramref name="accountIds"/> with a confirmed address that are neither frozen nor waiting for
    /// their erasure (ADR-0180).
    /// </summary>
    Task<IReadOnlySet<Guid>> ReachableAsync(IReadOnlyCollection<Guid> accountIds, CancellationToken cancellationToken);
}
