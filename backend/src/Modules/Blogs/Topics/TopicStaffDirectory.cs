using Microsoft.EntityFrameworkCore;
using Platform.Modules.Blogs.Contracts;

namespace Platform.Modules.Blogs.Topics;

/// <summary><see cref="ITopicStaff"/> over the schema <c>blogs</c> (E11-09, ADR-0186).</summary>
internal sealed class TopicStaffDirectory(BlogsDbContext db) : ITopicStaff
{
    public async Task<bool> IsStaffAsync(Guid topicId, Guid accountId, CancellationToken cancellationToken) =>
        await db.Subsites.AsNoTracking()
            .AnyAsync(s => s.Id == topicId && s.Type == SubsiteType.Topic && s.OwnerAccountId == accountId, cancellationToken)
        || await db.TopicModerators.AsNoTracking()
            .AnyAsync(m => m.SubsiteId == topicId && m.AccountId == accountId, cancellationToken);
}
