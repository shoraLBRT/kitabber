using Microsoft.EntityFrameworkCore;
using Platform.Modules.Comments.Contracts;

namespace Platform.Modules.Comments;

/// <summary><see cref="IShownComments"/> over the schema <c>comments</c> (E12-07, ADR-0213).</summary>
internal sealed class ShownComments(CommentsDbContext db) : IShownComments
{
    // The query filter of CommentsDbContext leaves the held comments out (ADR-0172).
    public async Task<IReadOnlySet<Guid>> AmongAsync(
        IReadOnlyCollection<Guid> commentIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(commentIds);
        return commentIds.Count == 0
            ? new HashSet<Guid>()
            : (await db.Comments.AsNoTracking()
                .Where(c => commentIds.Contains(c.Id) && c.DeletedAt == null)
                .Select(c => c.Id)
                .ToListAsync(cancellationToken))
            .ToHashSet();
    }
}
