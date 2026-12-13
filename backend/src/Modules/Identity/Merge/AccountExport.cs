namespace Platform.Modules.Identity.Merge;

/// <summary>
/// The accounts of another project of the owner, as that project hands them over for the merge plan (E18-06, ADR-0269).
/// Only what Identity merges by: the confirmed email and the external identities. No passwords, no names, no nicknames:
/// a profile stays in its own project (FR-ID-1, FR-ID-6). The format is described in ADR-0269, п. 2.
/// </summary>
/// <param name="Format">Always <see cref="AccountExport.FormatV1"/>.</param>
/// <param name="Project">The key of the project the accounts come from, such as <c>other-project</c>.</param>
/// <param name="Accounts">The accounts, at most <see cref="AccountExport.MaxAccounts"/>.</param>
public sealed record AccountExport(string? Format, string? Project, IReadOnlyList<ExportedAccount>? Accounts)
{
    public const string FormatV1 = "account-export/v1";

    public const int MaxAccounts = 200_000;

    public const int IdMaxLength = 64;
}

/// <summary>One account of the other project.</summary>
/// <param name="Id">The account's identifier in its project; unique in the export.</param>
/// <param name="Email">The email as the project stores it, or <c>null</c> for an account without one.</param>
/// <param name="EmailConfirmed">Whether the project confirmed the email by a code or a link.</param>
/// <param name="Identities">The pairs «provider, subject» linked to the account (ADR-0098).</param>
public sealed record ExportedAccount(
    string? Id, string? Email, bool EmailConfirmed, IReadOnlyList<ExportedIdentity>? Identities);

/// <summary>A pair «provider, subject» in the keys of ADR-0098: <c>yandex</c>, <c>vk</c>, <c>google</c>, <c>telegram</c>.</summary>
public sealed record ExportedIdentity(string? Provider, string? Subject);
