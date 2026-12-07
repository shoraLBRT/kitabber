using Microsoft.EntityFrameworkCore;
using Platform.Modules.Media.Contracts;

namespace Platform.Modules.Messages;

/// <summary>
/// A picture of a <see cref="DirectMessage"/> (E13-04, ADR-0215): a private upload of the sender in the Media module. A
/// picture belongs to one message only, so it goes with it: without this row no one can read the file, and the cleanup
/// of unused files removes it (ADR-0193).
/// </summary>
public sealed class MessageImage
{
    /// <summary>The file in the Media module.</summary>
    public required Guid MediaId { get; init; }

    public required Guid MessageId { get; init; }

    /// <summary>The place among the message's pictures, from 0.</summary>
    public required int Position { get; init; }
}

/// <summary>The files messages name (E06-13, ADR-0193): the pictures of every message.</summary>
public sealed class MessageMediaReferences(MessagesDbContext db) : IMediaReferences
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

        var found = await db.Images.AsNoTracking()
            .Where(i => ids.Contains(i.MediaId))
            .Select(i => i.MediaId)
            .ToListAsync(cancellationToken);
        return found.ToHashSet();
    }
}
