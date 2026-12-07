namespace Platform.Modules.Comments.Contracts;

/// <summary>
/// Which comments readers see now, for the workers host (E12-07, ADR-0213): answered over the schema <c>comments</c>
/// alone. Whether the post of a comment is published is the Posts module's answer.
/// </summary>
public interface IShownComments
{
    /// <summary>The comments among <paramref name="commentIds"/> that are neither deleted nor held for a moderator.</summary>
    Task<IReadOnlySet<Guid>> AmongAsync(IReadOnlyCollection<Guid> commentIds, CancellationToken cancellationToken);
}
