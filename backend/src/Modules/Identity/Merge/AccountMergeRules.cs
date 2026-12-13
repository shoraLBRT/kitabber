using Platform.Modules.Identity.Email;
using Platform.Modules.Identity.External;

namespace Platform.Modules.Identity.Merge;

/// <summary>A kitabber account as the merge rules see it: its key email, its pairs and whether it is going away.</summary>
/// <param name="Id">The <c>account_id</c>.</param>
/// <param name="NormalizedEmail">The normalised email (ADR-0020), or <c>null</c>.</param>
/// <param name="EmailConfirmed">Whether that email is confirmed.</param>
/// <param name="BeingDeleted">Whether the owner asked to delete the account (ADR-0180).</param>
/// <param name="Identities">Its pairs: provider → subject (one per provider, ADR-0098).</param>
public sealed record KnownAccount(
    Guid Id,
    string? NormalizedEmail,
    bool EmailConfirmed,
    bool BeingDeleted,
    IReadOnlyDictionary<string, string> Identities);

/// <summary>
/// The rules of the merge plan (E18-06, ADR-0269, п. 3–4) over the export and the kitabber accounts it touches. Pure:
/// the caller loads <see cref="KnownAccount"/>s, the rules decide; nothing here reads or writes the database.
/// </summary>
public static class AccountMergeRules
{
    /// <summary>The marker of a match by the confirmed email in <see cref="MergeRow.MatchedBy"/> and of an email to add in <see cref="MergeRow.Link"/>.</summary>
    public const string EmailKey = "email";

    /// <summary>The marker of a match by a pair in <see cref="MergeRow.MatchedBy"/>.</summary>
    public static string IdentityKey(string provider) => "identity:" + provider;

    /// <summary>The normalised emails the export would look up; malformed ones are left out.</summary>
    public static IReadOnlySet<string> Emails(IEnumerable<ExportedAccount> accounts) =>
        accounts.Select(a => EmailAddresses.Normalize(a.Email)).OfType<string>().ToHashSet(StringComparer.Ordinal);

    /// <summary>The subjects the export would look up.</summary>
    public static IReadOnlySet<string> Subjects(IEnumerable<ExportedAccount> accounts) =>
        accounts.SelectMany(a => a.Identities ?? []).Select(i => i?.Subject).OfType<string>()
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>The report rows for <paramref name="accounts"/>, in their order.</summary>
    /// <param name="accounts">The exported accounts.</param>
    /// <param name="known">The kitabber accounts whose email or pairs the export names, with all their pairs.</param>
    public static IReadOnlyList<MergeRow> Plan(IReadOnlyList<ExportedAccount> accounts, IReadOnlyCollection<KnownAccount> known)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        ArgumentNullException.ThrowIfNull(known);

        var byEmail = known.Where(k => k.NormalizedEmail is not null)
            .ToDictionary(k => k.NormalizedEmail!, StringComparer.Ordinal);
        var byPair = known.SelectMany(k => k.Identities.Select(p => (Pair: (p.Key, p.Value), k.Id)))
            .ToDictionary(x => x.Pair, x => x.Id);
        var byId = known.ToDictionary(k => k.Id);

        var rows = accounts.Select(Parse).ToList();
        MarkDuplicateIds(rows);
        MarkExportDuplicates(rows);
        return [.. rows.Select(r => Decide(r, byEmail, byPair, byId))];
    }

    private static Parsed Parse(ExportedAccount account)
    {
        var parsed = new Parsed(account.Id?.Trim() ?? string.Empty);
        if (string.IsNullOrWhiteSpace(account.Id) || parsed.ExportId.Length > AccountExport.IdMaxLength)
        {
            parsed.Issues.Add(new MergeIssue(MergeIssues.InvalidId));
        }

        if (account.Email is not null)
        {
            parsed.Email = EmailAddresses.Normalize(account.Email);
            if (parsed.Email is null)
            {
                parsed.Issues.Add(new MergeIssue(MergeIssues.InvalidEmail));
            }
        }

        parsed.EmailConfirmed = account.EmailConfirmed;
        foreach (var identity in account.Identities ?? [])
        {
            if (!ExternalProviders.IsValid(identity?.Provider) || !ExternalProviders.IsValidSubject(identity?.Subject))
            {
                parsed.Issues.Add(new MergeIssue(MergeIssues.InvalidIdentity, identity?.Provider));
                continue;
            }

            parsed.Pairs.Add((identity!.Provider!, identity.Subject!));
        }

        parsed.Rejected = parsed.Issues.Count > 0;
        return parsed;
    }

    private static void MarkDuplicateIds(List<Parsed> rows)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows.Where(r => r.ExportId.Length > 0))
        {
            if (!seen.Add(row.ExportId))
            {
                row.Issues.Add(new MergeIssue(MergeIssues.DuplicateId));
                row.Rejected = true;
            }
        }
    }

    private static void MarkExportDuplicates(List<Parsed> rows)
    {
        var valid = rows.Where(r => !r.Rejected).ToList();
        foreach (var group in valid.Where(r => r.Email is not null).GroupBy(r => r.Email!, StringComparer.Ordinal)
                     .Where(g => g.Count() > 1))
        {
            foreach (var row in group)
            {
                row.Issues.Add(new MergeIssue(MergeIssues.DuplicateEmailInExport));
            }
        }

        foreach (var group in valid.SelectMany(r => r.Pairs.Distinct().Select(p => (Row: r, Pair: p)))
                     .GroupBy(x => x.Pair).Where(g => g.Count() > 1))
        {
            foreach (var (row, pair) in group)
            {
                row.Issues.Add(new MergeIssue(MergeIssues.DuplicateIdentityInExport, pair.Provider));
            }
        }

        foreach (var row in valid)
        {
            foreach (var provider in row.Pairs.GroupBy(p => p.Provider, StringComparer.Ordinal)
                         .Where(g => g.Distinct().Count() > 1).Select(g => g.Key))
            {
                row.Issues.Add(new MergeIssue(MergeIssues.TwoIdentitiesOfProvider, provider));
            }
        }
    }

    private static MergeRow Decide(
        Parsed row,
        Dictionary<string, KnownAccount> byEmail,
        Dictionary<(string, string), Guid> byPair,
        Dictionary<Guid, KnownAccount> byId)
    {
        if (row.Rejected)
        {
            return new MergeRow(row.ExportId, MergeOutcomes.Rejected, null, [], [], row.Issues);
        }

        var matchedBy = new List<string>();
        var candidates = new List<Guid>();
        if (row.Email is not null && byEmail.TryGetValue(row.Email, out var owner))
        {
            // Only two confirmed emails are the same person (FR-ID-3, ADR-0020); a false match is worse than a miss.
            if (!row.EmailConfirmed)
            {
                row.Issues.Add(new MergeIssue(MergeIssues.EmailUnconfirmedThere, Accounts: [owner.Id]));
            }
            else if (!owner.EmailConfirmed)
            {
                row.Issues.Add(new MergeIssue(MergeIssues.EmailUnconfirmedHere, Accounts: [owner.Id]));
            }
            else
            {
                matchedBy.Add(EmailKey);
                candidates.Add(owner.Id);
            }
        }

        var matchedProviders = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pair in row.Pairs.Distinct())
        {
            if (byPair.TryGetValue(pair, out var holder))
            {
                matchedBy.Add(IdentityKey(pair.Provider));
                matchedProviders.Add(pair.Provider);
                candidates.Add(holder);
            }
        }

        var distinct = candidates.Distinct().ToList();
        if (distinct.Count > 1)
        {
            row.Issues.Add(new MergeIssue(MergeIssues.AccountsDisagree, Accounts: distinct));
            return new MergeRow(row.ExportId, MergeOutcomes.Conflict, null, matchedBy, [], row.Issues);
        }

        if (distinct.Count == 0)
        {
            return new MergeRow(
                row.ExportId, row.Issues.Count > 0 ? MergeOutcomes.Conflict : MergeOutcomes.New, null, [], [], row.Issues);
        }

        var account = byId[distinct[0]];
        var link = new List<string>();
        if (row.Email is not null && row.EmailConfirmed && !matchedBy.Contains(EmailKey))
        {
            if (account.NormalizedEmail is null)
            {
                link.Add(EmailKey);
            }
            else if (!string.Equals(account.NormalizedEmail, row.Email, StringComparison.Ordinal))
            {
                row.Issues.Add(new MergeIssue(MergeIssues.EmailsDiffer, Accounts: [account.Id]));
            }
        }

        foreach (var (provider, subject) in row.Pairs.Distinct().Where(p => !matchedProviders.Contains(p.Provider)))
        {
            if (!account.Identities.TryGetValue(provider, out var linked))
            {
                link.Add(provider);
            }
            else if (!string.Equals(linked, subject, StringComparison.Ordinal))
            {
                // A pair is never moved or replaced silently (FR-ID-4): one identity of a provider per account.
                row.Issues.Add(new MergeIssue(MergeIssues.ProviderTaken, provider, [account.Id]));
            }
        }

        if (account.BeingDeleted)
        {
            row.Issues.Add(new MergeIssue(MergeIssues.AccountBeingDeleted, Accounts: [account.Id]));
        }

        return row.Issues.Count > 0
            ? new MergeRow(row.ExportId, MergeOutcomes.Conflict, account.Id, matchedBy, [], row.Issues)
            : new MergeRow(row.ExportId, MergeOutcomes.Match, account.Id, matchedBy, link.Distinct().ToList(), []);
    }

    private sealed class Parsed(string exportId)
    {
        public string ExportId { get; } = exportId;

        public string? Email { get; set; }

        public bool EmailConfirmed { get; set; }

        public List<(string Provider, string Subject)> Pairs { get; } = [];

        public List<MergeIssue> Issues { get; } = [];

        public bool Rejected { get; set; }
    }
}
