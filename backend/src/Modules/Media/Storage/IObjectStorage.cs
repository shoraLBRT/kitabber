namespace Platform.Modules.Media.Storage;

/// <summary>An object as the storage keeps it: its bytes are read with <see cref="IObjectStorage.OpenReadAsync"/>.</summary>
/// <param name="Key">The object's key.</param>
/// <param name="ContentType">The MIME type the object was saved with.</param>
/// <param name="Size">The size in bytes.</param>
public sealed record StoredObject(string Key, string ContentType, long Size);

/// <summary>
/// The object storage of media (ADR-0030): an S3-compatible service on the stands, MinIO locally
/// (<see cref="S3ObjectStorage"/>), and <see cref="InMemoryObjectStorage"/> in tests. Keys are opaque strings made by
/// <see cref="StorageKeys"/>; the storage knows nothing of owners or kinds.
/// </summary>
public interface IObjectStorage
{
    /// <summary>Saves <paramref name="content"/> under <paramref name="key"/>, replacing an object with that key.</summary>
    Task PutAsync(string key, Stream content, string contentType, CancellationToken cancellationToken);

    /// <summary>The object's description, or <c>null</c> when there is no object with <paramref name="key"/>.</summary>
    Task<StoredObject?> FindAsync(string key, CancellationToken cancellationToken);

    /// <summary>The object's bytes, or <c>null</c> when there is no object with <paramref name="key"/>. Dispose the stream.</summary>
    Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken);

    /// <summary>
    /// The object's bytes from <paramref name="offset"/> to its end, or <c>null</c> when there is no object with
    /// <paramref name="key"/>: a byte range of an audio file or a download (ADR-0158). Dispose the stream.
    /// </summary>
    Task<Stream?> OpenReadAsync(string key, long offset, CancellationToken cancellationToken);

    /// <summary>
    /// A signed address that lets anyone holding it put one object under <paramref name="key"/> with a plain HTTP
    /// <c>PUT</c> until <paramref name="expiresAt"/>: how the Telegram gateway, which has no key of the storage, puts the
    /// files it downloads (ADR-0240). The address is a secret for its lifetime.
    /// </summary>
    Task<Uri> GetUploadUrlAsync(string key, DateTimeOffset expiresAt, CancellationToken cancellationToken);

    /// <summary>Removes the object; removing a missing one is not an error.</summary>
    Task DeleteAsync(string key, CancellationToken cancellationToken);

    /// <summary>
    /// Removes every object under the folder <paramref name="folder"/> (the keys that begin with it and a slash): a
    /// transcoded video or the videos of a GIF (ADR-0193). Removing an empty folder is not an error.
    /// </summary>
    Task DeleteFolderAsync(string folder, CancellationToken cancellationToken);
}
