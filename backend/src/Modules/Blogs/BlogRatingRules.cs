using Microsoft.EntityFrameworkCore;
using Platform.Modules.Blogs.Contracts;

namespace Platform.Modules.Blogs;

/// <summary><see cref="IBlogRatingRules"/> over the schema <c>blogs</c> (ADR-0206).</summary>
internal sealed class BlogRatingRules(BlogsDbContext db) : IBlogRatingRules
{
    public async Task<BlogRatingExclusions> ExclusionsAsync(CancellationToken cancellationToken)
    {
        var owners = await db.Subsites.AsNoTracking()
            .Where(s => s.Type == SubsiteType.Personal && s.OwnerAccountId != null
                && (s.HiddenProfile || s.FrozenAt != null || s.ErasedAt != null))
            .Select(s => s.OwnerAccountId!.Value)
            .ToListAsync(cancellationToken);
        var topics = await db.Subsites.AsNoTracking()
            .Where(s => s.Type == SubsiteType.Topic && s.HiddenByAdmin)
            .Select(s => s.Id)
            .ToListAsync(cancellationToken);
        return new BlogRatingExclusions(owners, topics);
    }
}
