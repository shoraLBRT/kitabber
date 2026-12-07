using Microsoft.EntityFrameworkCore;
using Platform.Modules.Blogs.Contracts;

namespace Platform.Modules.Blogs;

/// <summary><see cref="IBlogNames"/> over the schema <c>blogs</c> (E12-07, ADR-0213).</summary>
internal sealed class BlogNames(BlogsDbContext db) : IBlogNames
{
    public async Task<IReadOnlyList<BlogName>> FindAsync(
        IReadOnlyCollection<Guid> blogIds, IReadOnlyCollection<Guid> ownerAccountIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(blogIds);
        ArgumentNullException.ThrowIfNull(ownerAccountIds);
        if (blogIds.Count == 0 && ownerAccountIds.Count == 0)
        {
            return [];
        }

        var rows = await db.Subsites.AsNoTracking()
            .Where(s => blogIds.Contains(s.Id)
                || (s.Type == SubsiteType.Personal && s.OwnerAccountId != null && ownerAccountIds.Contains(s.OwnerAccountId.Value)))
            .Where(s => s.FrozenAt == null && s.ErasedAt == null && !s.HiddenByAdmin)
            .Select(s => new { s.Id, s.Type, s.OwnerAccountId, s.Name, s.Nickname })
            .ToListAsync(cancellationToken);
        return
        [
            .. rows.Select(s => new BlogName(
                s.Id,
                s.Type == SubsiteType.Personal ? BlogKind.Personal : BlogKind.Topic,
                s.OwnerAccountId,
                s.Name ?? (s.Nickname is null ? null : "@" + s.Nickname))),
        ];
    }
}
