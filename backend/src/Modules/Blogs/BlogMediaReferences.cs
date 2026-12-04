using Microsoft.EntityFrameworkCore;
using Platform.Modules.Media.Contracts;

namespace Platform.Modules.Blogs;

/// <summary>The files blogs and topics name (E06-13, ADR-0193): avatars and covers, of any blog, frozen or not.</summary>
public sealed class BlogMediaReferences(BlogsDbContext db) : IMediaReferences
{
    public async Task<IReadOnlySet<Guid>> FindReferencedAsync(
        IReadOnlyCollection<Guid> mediaIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(mediaIds);
        var ids = mediaIds.Distinct().ToList();
        if (ids.Count == 0)
        {
            return new HashSet<Guid>();
        }

        var subsites = db.Subsites.IgnoreQueryFilters().AsNoTracking();
        var found = await subsites
            .Where(s => s.AvatarMediaId != null && ids.Contains(s.AvatarMediaId.Value))
            .Select(s => s.AvatarMediaId!.Value)
            .Union(subsites
                .Where(s => s.CoverMediaId != null && ids.Contains(s.CoverMediaId.Value))
                .Select(s => s.CoverMediaId!.Value))
            .ToListAsync(cancellationToken);
        return found.ToHashSet();
    }
}
