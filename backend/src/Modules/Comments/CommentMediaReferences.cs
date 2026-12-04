using Microsoft.EntityFrameworkCore;
using Platform.Modules.Media.Contracts;

namespace Platform.Modules.Comments;

/// <summary>The files comments name (E06-13, ADR-0193): the attachments of every comment, deleted or not.</summary>
public sealed class CommentMediaReferences(CommentsDbContext db) : IMediaReferences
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

        var found = await db.Attachments.IgnoreQueryFilters().AsNoTracking()
            .Where(a => ids.Contains(a.MediaId))
            .Select(a => a.MediaId)
            .Distinct()
            .ToListAsync(cancellationToken);
        return found.ToHashSet();
    }
}
