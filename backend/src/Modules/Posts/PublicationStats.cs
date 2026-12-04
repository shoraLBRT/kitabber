using Microsoft.EntityFrameworkCore;
using Platform.Modules.Posts.Contracts;

namespace Platform.Modules.Posts;

/// <summary>
/// <see cref="IPublicationStats"/> over the schema <c>posts</c> (E15-14, ADR-0199): reposts are not posts here, and a
/// deleted post still counts on the day it was published — the filter of deleted posts is lifted.
/// </summary>
internal sealed class PublicationStats(PostsDbContext db) : IPublicationStats
{
    public async Task<IReadOnlyDictionary<DateOnly, int>> ByDayAsync(
        DateTimeOffset since, DateTimeOffset until, CancellationToken cancellationToken)
    {
        var moments = await db.Posts.IgnoreQueryFilters().AsNoTracking()
            .Where(p => p.RepostOfPostId == null && p.PublishedAt >= since && p.PublishedAt < until)
            .Select(p => p.PublishedAt!.Value)
            .ToListAsync(cancellationToken);

        // Counted in memory: the period is at most a year, and the analytics database takes this over (ADR-0199).
        return moments.CountBy(at => DateOnly.FromDateTime(at.UtcDateTime)).ToDictionary();
    }
}
