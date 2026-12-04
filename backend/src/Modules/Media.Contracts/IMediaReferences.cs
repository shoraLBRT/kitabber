namespace Platform.Modules.Media.Contracts;

/// <summary>
/// The content of one module that names uploaded files (E06-13, ADR-0193): posts and their versions, comments, blogs.
/// The Media module never reads another module's tables; the cleanup of unused files asks every implementation which
/// of the files it is about to remove are still named somewhere, and removes only those none of them names. A module
/// that stores the identifier of an uploaded file registers one implementation, in the workers host as well.
/// </summary>
public interface IMediaReferences
{
    /// <summary>
    /// Those of <paramref name="mediaIds"/> the module's content names anywhere — published or not, deleted or not,
    /// in any version. When unsure, a file counts as named: keeping a file is always safe, removing one is not.
    /// </summary>
    Task<IReadOnlySet<Guid>> FindReferencedAsync(IReadOnlyCollection<Guid> mediaIds, CancellationToken cancellationToken);
}
