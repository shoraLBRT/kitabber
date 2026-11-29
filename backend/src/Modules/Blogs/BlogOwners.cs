using Microsoft.EntityFrameworkCore;
using Platform.Modules.Blogs.Contracts;

namespace Platform.Modules.Blogs;

/// <summary><see cref="IBlogOwners"/> over the schema <c>blogs</c> (ADR-0148).</summary>
internal sealed class BlogOwners(BlogsDbContext db) : IBlogOwners
{
    public async Task<IReadOnlyDictionary<Guid, Guid>> PersonalOwnersAsync(
        IReadOnlyCollection<Guid> blogIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(blogIds);
        if (blogIds.Count == 0)
        {
            return new Dictionary<Guid, Guid>();
        }

        return await db.Subsites.AsNoTracking()
            .Where(s => blogIds.Contains(s.Id) && s.Type == SubsiteType.Personal && s.OwnerAccountId != null)
            .ToDictionaryAsync(s => s.Id, s => s.OwnerAccountId!.Value, cancellationToken);
    }
}
