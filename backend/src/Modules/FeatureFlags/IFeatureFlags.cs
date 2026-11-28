using Microsoft.EntityFrameworkCore;

namespace Platform.Modules.FeatureFlags;

/// <summary>
/// The current values of the flags (ADR-0125). Read on every call, with no cache in the process, so a change an
/// operator makes is what the next request sees, in every replica of the API, without a deploy or a restart.
/// </summary>
public interface IFeatureFlags
{
    /// <summary>Every flag of the catalog with its current value, by name.</summary>
    Task<IReadOnlyDictionary<string, bool>> GetAllAsync(CancellationToken cancellationToken);

    /// <summary>Sets a flag of the catalog; false when the platform has no flag of that name.</summary>
    Task<bool> SetAsync(string name, bool enabled, CancellationToken cancellationToken);
}

/// <summary>The flags in the module's database: the catalog's defaults overlaid with the rows an operator set.</summary>
public sealed class DatabaseFeatureFlags(FeatureFlagsDbContext db, TimeProvider time) : IFeatureFlags
{
    public async Task<IReadOnlyDictionary<string, bool>> GetAllAsync(CancellationToken cancellationToken)
    {
        var stored = await db.Flags.AsNoTracking()
            .ToDictionaryAsync(f => f.Name, f => f.Enabled, StringComparer.Ordinal, cancellationToken);
        // A row of a flag that is no longer in the catalog is ignored: its feature is finished or gone.
        return FeatureFlagCatalog.All.ToDictionary(
            f => f.Name, f => stored.TryGetValue(f.Name, out var enabled) ? enabled : f.Default, StringComparer.Ordinal);
    }

    public async Task<bool> SetAsync(string name, bool enabled, CancellationToken cancellationToken)
    {
        if (FeatureFlagCatalog.Find(name) is null)
        {
            return false;
        }

        var row = await db.Flags.SingleOrDefaultAsync(f => f.Name == name, cancellationToken);
        if (row is null)
        {
            row = new FeatureFlag { Name = name };
            db.Flags.Add(row);
        }

        row.Enabled = enabled;
        row.UpdatedAt = time.GetUtcNow();
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }
}
