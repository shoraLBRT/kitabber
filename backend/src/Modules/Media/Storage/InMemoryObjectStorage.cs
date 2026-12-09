using System.Collections.Concurrent;

namespace Platform.Modules.Media.Storage;

/// <summary>
/// The fake object storage of tests (<c>Media:Storage:Provider=InMemory</c>): objects live in the process and are lost
/// with it. Not shared between instances, so never on a stand.
/// </summary>
public sealed class InMemoryObjectStorage : IObjectStorage
{
    private readonly ConcurrentDictionary<string, (string ContentType, byte[] Bytes)> _objects = new(StringComparer.Ordinal);

    /// <summary>The keys of the stored objects, for assertions.</summary>
    public IReadOnlyCollection<string> Keys => [.. _objects.Keys];

    public async Task PutAsync(string key, Stream content, string contentType, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(content);
        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, cancellationToken);
        _objects[key] = (contentType, buffer.ToArray());
    }

    /// <summary>The scheme of <see cref="GetUploadUrlAsync"/>: no HTTP, the test puts the bytes by <see cref="AcceptAsync"/>.</summary>
    public const string UploadScheme = "memory";

    public Task<Uri> GetUploadUrlAsync(string key, DateTimeOffset expiresAt, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return Task.FromResult(new Uri($"{UploadScheme}:///{Uri.EscapeDataString(key)}"));
    }

    /// <summary>Puts <paramref name="content"/> where an address of <see cref="GetUploadUrlAsync"/> points, as a PUT would.</summary>
    public Task AcceptAsync(Uri uploadUrl, byte[] content, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(uploadUrl);
        if (uploadUrl.Scheme != UploadScheme)
        {
            throw new ArgumentException("Not an upload address of this storage.", nameof(uploadUrl));
        }

        _objects[Uri.UnescapeDataString(uploadUrl.AbsolutePath.TrimStart('/'))] = ("application/octet-stream", [.. content]);
        return Task.CompletedTask;
    }

    public Task<StoredObject?> FindAsync(string key, CancellationToken cancellationToken) =>
        Task.FromResult(_objects.TryGetValue(key, out var o) ? new StoredObject(key, o.ContentType, o.Bytes.Length) : null);

    public Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken) =>
        Task.FromResult<Stream?>(_objects.TryGetValue(key, out var o) ? new MemoryStream(o.Bytes, writable: false) : null);

    public Task<Stream?> OpenReadAsync(string key, long offset, CancellationToken cancellationToken) =>
        Task.FromResult<Stream?>(_objects.TryGetValue(key, out var o)
            ? new MemoryStream(o.Bytes, (int)Math.Min(offset, o.Bytes.Length), o.Bytes.Length - (int)Math.Min(offset, o.Bytes.Length), writable: false)
            : null);

    public Task DeleteAsync(string key, CancellationToken cancellationToken)
    {
        _objects.TryRemove(key, out _);
        return Task.CompletedTask;
    }

    public Task DeleteFolderAsync(string folder, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        var prefix = folder.TrimEnd('/') + "/";
        foreach (var key in _objects.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)))
        {
            _objects.TryRemove(key, out _);
        }

        return Task.CompletedTask;
    }

    /// <summary>Removes every object: a test's clean start.</summary>
    public void Clear() => _objects.Clear();
}
