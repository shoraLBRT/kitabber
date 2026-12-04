using Microsoft.EntityFrameworkCore;
using Platform.Modules.Identity.Contracts;

namespace Platform.Modules.Identity.Access;

/// <summary><see cref="IRegistrationStats"/> over the schema <c>identity</c> (E15-14, ADR-0199).</summary>
internal sealed class RegistrationStats(IdentityDbContext db) : IRegistrationStats
{
    public async Task<IReadOnlyDictionary<DateOnly, int>> ByDayAsync(
        DateTimeOffset since, DateTimeOffset until, CancellationToken cancellationToken)
    {
        var moments = await db.Accounts.AsNoTracking()
            .Where(a => a.CreatedAt >= since && a.CreatedAt < until)
            .Select(a => a.CreatedAt)
            .ToListAsync(cancellationToken);

        // Counted in memory: the period is at most a year, and the analytics database takes this over (ADR-0199).
        return moments.CountBy(at => DateOnly.FromDateTime(at.UtcDateTime)).ToDictionary();
    }
}
