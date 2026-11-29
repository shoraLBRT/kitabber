using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;

namespace Platform.Modules.Media.LinkPreviews;

/// <summary>
/// The previews of links through the shared cache (E06-10, ADR-0138): a link is read once per
/// <see cref="Lifetime"/>, and a link without a preview is not read again for <see cref="FailureLifetime"/>, so a
/// pasted link costs the third-party site one request whoever pastes it. When the cache does not answer, the link is read.
/// </summary>
public sealed partial class LinkPreviewCache(
    ILinkPreviewFetcher fetcher, IDistributedCache cache, TimeProvider time, ILogger<LinkPreviewCache> logger)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(24);
    public static readonly TimeSpan FailureLifetime = TimeSpan.FromMinutes(10);

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    /// <summary>The key of <paramref name="url"/>: a hash, so a long link makes no long key.</summary>
    public static string Key(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        return "media:link-preview:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(url.AbsoluteUri)));
    }

    /// <summary>The preview of <paramref name="url"/> (checked by <see cref="LinkUrls"/>), or null when it has none.</summary>
    public async Task<LinkPreview?> GetAsync(Uri url, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(url);
        var key = Key(url);
        var cached = true;
        try
        {
            if (await cache.GetAsync(key, ct) is { } bytes
                && JsonSerializer.Deserialize<Stored>(bytes, _json) is { } stored
                && stored.ExpiresAt > time.GetUtcNow())
            {
                return stored.Preview;
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogCacheFailed(logger, exception);
            cached = false;
        }

        var fetch = await fetcher.FetchAsync(url, ct);
        if (cached)
        {
            var lifetime = fetch.Preview is null ? FailureLifetime : Lifetime;
            try
            {
                var entry = JsonSerializer.SerializeToUtf8Bytes(new Stored(time.GetUtcNow() + lifetime, fetch.Preview), _json);
                await cache.SetAsync(key, entry, new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = lifetime }, ct);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogCacheFailed(logger, exception);
            }
        }

        return fetch.Preview;
    }

    private sealed record Stored(DateTimeOffset ExpiresAt, LinkPreview? Preview);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The cache of link previews failed; reading the link.")]
    private static partial void LogCacheFailed(ILogger logger, Exception exception);
}
