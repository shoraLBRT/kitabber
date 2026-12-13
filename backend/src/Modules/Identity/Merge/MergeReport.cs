namespace Platform.Modules.Identity.Merge;

/// <summary>
/// The report of a dry run of the merge (E18-06, ADR-0269): what would happen to every exported account, and nothing
/// done. It names kitabber accounts only by <c>account_id</c> and carries no emails, so it can be attached to an issue.
/// </summary>
/// <param name="Format">Always <see cref="MergeReport.FormatV1"/>.</param>
/// <param name="Project">The project of the export.</param>
/// <param name="GeneratedAt">When the report was made.</param>
/// <param name="Summary">The counts of the outcomes.</param>
/// <param name="Rows">One row per exported account, in the order of the export.</param>
public sealed record MergeReport(
    string Format, string Project, DateTimeOffset GeneratedAt, MergeSummary Summary, IReadOnlyList<MergeRow> Rows)
{
    public const string FormatV1 = "account-merge-report/v1";
}

/// <param name="Accounts">The rows of the export.</param>
/// <param name="New">Rows of <see cref="MergeOutcomes.New"/>.</param>
/// <param name="Matched">Rows of <see cref="MergeOutcomes.Match"/>.</param>
/// <param name="Conflicts">Rows of <see cref="MergeOutcomes.Conflict"/>.</param>
/// <param name="Rejected">Rows of <see cref="MergeOutcomes.Rejected"/>.</param>
public sealed record MergeSummary(int Accounts, int New, int Matched, int Conflicts, int Rejected);

/// <summary>What would happen to one exported account.</summary>
/// <param name="ExportId">The account's identifier in the other project (empty when the row had none).</param>
/// <param name="Outcome">One of <see cref="MergeOutcomes"/>.</param>
/// <param name="AccountId">The kitabber account it is the same person as, for a match.</param>
/// <param name="MatchedBy">What matched: <c>email</c>, <c>identity:&lt;provider&gt;</c>.</param>
/// <param name="Link">The providers whose pairs a merge would add to <paramref name="AccountId"/>.</param>
/// <param name="Issues">Why the row is a conflict or rejected; empty for a clean row.</param>
public sealed record MergeRow(
    string ExportId,
    string Outcome,
    Guid? AccountId,
    IReadOnlyList<string> MatchedBy,
    IReadOnlyList<string> Link,
    IReadOnlyList<MergeIssue> Issues);

/// <summary>One reason a row needs a person's decision.</summary>
/// <param name="Code">One of <see cref="MergeIssues"/>.</param>
/// <param name="Provider">The provider concerned, if any.</param>
/// <param name="Accounts">The kitabber accounts concerned, if any.</param>
public sealed record MergeIssue(string Code, string? Provider = null, IReadOnlyList<Guid>? Accounts = null);

/// <summary>The outcomes of a row (ADR-0269, п. 3).</summary>
public static class MergeOutcomes
{
    /// <summary>No kitabber account matches: the merge brings the account as a new one.</summary>
    public const string New = "new";

    /// <summary>Exactly one kitabber account matches and nothing disagrees: the merge joins the two.</summary>
    public const string Match = "match";

    /// <summary>The row needs a person's decision; the merge leaves it alone.</summary>
    public const string Conflict = "conflict";

    /// <summary>The row is malformed; the other project fixes its export.</summary>
    public const string Rejected = "rejected";
}

/// <summary>The codes of <see cref="MergeIssue"/> (ADR-0269, п. 4).</summary>
public static class MergeIssues
{
    public const string InvalidId = "invalid_id";
    public const string DuplicateId = "duplicate_id";
    public const string InvalidEmail = "invalid_email";
    public const string InvalidIdentity = "invalid_identity";
    public const string DuplicateEmailInExport = "duplicate_email_in_export";
    public const string DuplicateIdentityInExport = "duplicate_identity_in_export";
    public const string TwoIdentitiesOfProvider = "two_identities_of_provider";
    public const string EmailUnconfirmedThere = "email_unconfirmed_there";
    public const string EmailUnconfirmedHere = "email_unconfirmed_here";
    public const string AccountsDisagree = "accounts_disagree";
    public const string EmailsDiffer = "emails_differ";
    public const string ProviderTaken = "provider_taken";
    public const string AccountBeingDeleted = "account_being_deleted";
}
