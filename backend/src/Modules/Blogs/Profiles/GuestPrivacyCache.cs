using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;
using Platform.Modules.Blogs.Contracts;

namespace Platform.Modules.Blogs.Profiles;

/// <summary>
/// What guests do not see (E04-10, ADR-0128) in the shared cache: every guest's feed asks for it, and a cached feed page
/// must not touch the database (ADR-0080). It is read once from <c>blogs.subsites</c>, kept for <see cref="Lifetime"/> at
/// most and dropped whenever an owner changes the privacy. When the cache does not answer, it is read from the database.
/// </summary>
public sealed partial class GuestPrivacyCache(
    BlogsDbContext db, IDistributedCache cache, TimeProvider time, ILogger<GuestPrivacyCache> logger)
{
    /// <summary>How long the cached answer is given at most; a change of the privacy drops it at once.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    /// <summary>The key of the cached answer.</summary>
    public const string Key = "blogs:guest-privacy";

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    /// <summary>The hidden profiles and the authors whose posts guests do not see.</summary>
    public async Task<GuestPrivacy> GetAsync(CancellationToken ct)
    {
        var cached = true;
        try
        {
            if (await cache.GetAsync(Key, ct) is { } bytes
                && JsonSerializer.Deserialize<Stored>(bytes, _json) is { } stored
                && stored.ExpiresAt > time.GetUtcNow())
            {
                return new GuestPrivacy(stored.HiddenBlogs, stored.AuthorsHiddenFromGuests)
                {
                    HiddenTopics = stored.HiddenTopics ?? [],
                };
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogCacheFailed(logger, exception);
            cached = false;
        }

        var hidden = await db.Subsites.AsNoTracking()
            .Where(s => s.Type == SubsiteType.Personal && s.HiddenProfile)
            .Select(s => new { s.Id, s.OwnerAccountId, s.ShowPostsToEveryone })
            .ToListAsync(ct);
        // The topics the administration hid (ADR-0176) ride in the same entry: every feed asks for them too.
        var hiddenTopics = await db.Subsites.AsNoTracking()
            .Where(s => s.Type == SubsiteType.Topic && s.HiddenByAdmin)
            .Select(s => s.Id)
            .ToListAsync(ct);
        var result = new GuestPrivacy(
            [.. hidden.Select(s => s.Id)],
            [.. hidden.Where(s => !s.ShowPostsToEveryone && s.OwnerAccountId != null).Select(s => s.OwnerAccountId!.Value)])
        {
            HiddenTopics = hiddenTopics,
        };
        if (cached)
        {
            try
            {
                var entry = JsonSerializer.SerializeToUtf8Bytes(
                    new Stored(time.GetUtcNow() + Lifetime, result.HiddenBlogs, result.AuthorsHiddenFromGuests, result.HiddenTopics), _json);
                await cache.SetAsync(
                    Key, entry, new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = Lifetime }, ct);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogCacheFailed(logger, exception);
            }
        }

        return result;
    }

    /// <summary>Drops the cached answer: an owner changed the privacy, or the administration hid or showed a topic.</summary>
    public async Task DropAsync(CancellationToken ct)
    {
        try
        {
            await cache.RemoveAsync(Key, ct);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogCacheFailed(logger, exception);
        }
    }

    private sealed record Stored(
        DateTimeOffset ExpiresAt,
        IReadOnlyCollection<Guid> HiddenBlogs,
        IReadOnlyCollection<Guid> AuthorsHiddenFromGuests,
        IReadOnlyCollection<Guid>? HiddenTopics);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The cache of the guest privacy failed; reading the database.")]
    private static partial void LogCacheFailed(ILogger logger, Exception exception);
}
