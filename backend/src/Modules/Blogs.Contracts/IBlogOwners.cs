namespace Platform.Modules.Blogs.Contracts;

/// <summary>
/// Who owns the personal blogs other modules name (E05-21, ADR-0148), for the workers host too: the Blogs module answers
/// over its own tables, with no pictures, so the caller needs nothing but the schema <c>blogs</c>.
/// </summary>
public interface IBlogOwners
{
    /// <summary>
    /// The owners of the personal blogs among <paramref name="blogIds"/>, by blog, read at once. A topic, a blog without
    /// an owner and a blog that does not exist are left out.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, Guid>> PersonalOwnersAsync(
        IReadOnlyCollection<Guid> blogIds, CancellationToken cancellationToken);
}
