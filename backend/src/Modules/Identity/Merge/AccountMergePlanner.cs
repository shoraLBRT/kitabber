using Microsoft.EntityFrameworkCore;

namespace Platform.Modules.Identity.Merge;

/// <summary>
/// The dry run of the merge (E18-06, ADR-0269): reads the kitabber accounts an export names and answers the report of
/// <see cref="AccountMergeRules"/>. It only reads — no tracking, no save, no journal line — so the database is the same
/// after it as before.
/// </summary>
public sealed class AccountMergePlanner(IdentityDbContext db, TimeProvider time)
{
    /// <summary>How many keys go into one query.</summary>
    public const int ChunkSize = 1000;

    /// <summary>Why <paramref name="export"/> cannot be planned at all, or <c>null</c> when it can.</summary>
    public static string? Validate(AccountExport? export) => export switch
    {
        null => "The export is empty.",
        { Format: not AccountExport.FormatV1 } => $"Unknown format '{export.Format}'; expected '{AccountExport.FormatV1}'.",
        { Project: null } or { Project.Length: 0 or > AccountExport.IdMaxLength } =>
            $"The project key is required, at most {AccountExport.IdMaxLength} characters.",
        { Accounts: null } => "The export has no 'accounts' list.",
        { Accounts.Count: > AccountExport.MaxAccounts } =>
            $"Too many accounts: at most {AccountExport.MaxAccounts} in one export.",
        _ => null,
    };

    /// <summary>The report for <paramref name="export"/>; it must pass <see cref="Validate"/>.</summary>
    public async Task<MergeReport> PlanAsync(AccountExport export, CancellationToken cancellationToken)
    {
        if (Validate(export) is { } error)
        {
            throw new ArgumentException(error, nameof(export));
        }

        var accounts = export.Accounts!.Select(a => a ?? new ExportedAccount(null, null, false, null)).ToList();
        var known = await KnownAsync(accounts, cancellationToken);
        var rows = AccountMergeRules.Plan(accounts, known);
        var summary = new MergeSummary(
            rows.Count,
            rows.Count(r => r.Outcome == MergeOutcomes.New),
            rows.Count(r => r.Outcome == MergeOutcomes.Match),
            rows.Count(r => r.Outcome == MergeOutcomes.Conflict),
            rows.Count(r => r.Outcome == MergeOutcomes.Rejected));
        return new MergeReport(MergeReport.FormatV1, export.Project!, time.GetUtcNow(), summary, rows);
    }

    private async Task<IReadOnlyCollection<KnownAccount>> KnownAsync(
        IReadOnlyList<ExportedAccount> accounts, CancellationToken cancellationToken)
    {
        var ids = new HashSet<Guid>();
        foreach (var chunk in AccountMergeRules.Emails(accounts).Chunk(ChunkSize))
        {
            ids.UnionWith(await db.Accounts.AsNoTracking()
                .Where(a => a.NormalizedEmail != null && chunk.Contains(a.NormalizedEmail))
                .Select(a => a.Id)
                .ToListAsync(cancellationToken));
        }

        var pairs = accounts.SelectMany(a => a.Identities ?? [])
            .Where(i => i?.Provider is not null && i.Subject is not null)
            .Select(i => (i!.Provider!, i.Subject!))
            .ToHashSet();
        foreach (var chunk in AccountMergeRules.Subjects(accounts).Chunk(ChunkSize))
        {
            var found = await db.ExternalIdentities.AsNoTracking()
                .Where(i => chunk.Contains(i.Subject))
                .Select(i => new { i.AccountId, i.Provider, i.Subject })
                .ToListAsync(cancellationToken);
            ids.UnionWith(found.Where(i => pairs.Contains((i.Provider, i.Subject))).Select(i => i.AccountId));
        }

        var known = new List<KnownAccount>();
        foreach (var chunk in ids.Chunk(ChunkSize))
        {
            var rows = await db.Accounts.AsNoTracking()
                .Where(a => chunk.Contains(a.Id))
                .Select(a => new { a.Id, a.NormalizedEmail, a.EmailConfirmedAt, a.DeletionRequestedAt })
                .ToListAsync(cancellationToken);
            var identities = (await db.ExternalIdentities.AsNoTracking()
                    .Where(i => chunk.Contains(i.AccountId))
                    .Select(i => new { i.AccountId, i.Provider, i.Subject })
                    .ToListAsync(cancellationToken))
                .ToLookup(i => i.AccountId);
            known.AddRange(rows.Select(a => new KnownAccount(
                a.Id,
                a.NormalizedEmail,
                a.EmailConfirmedAt is not null,
                a.DeletionRequestedAt is not null,
                identities[a.Id].ToDictionary(i => i.Provider, i => i.Subject, StringComparer.Ordinal))));
        }

        return known;
    }
}
