using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;
using Platform.Modules.Posts.Contracts;

namespace Platform.Modules.Blogs.Topics;

/// <summary>
/// The posts of each topic for the last <see cref="TopicCatalogRules.ActivityPeriod"/> (E14-05, ADR-0220) in the shared
/// cache: the catalogue is open to everyone and must not count the posts on every request, and its pages read one after
/// another go by the same numbers. They are asked from <see cref="ITopicActivity"/> and kept for <see cref="Lifetime"/>.
/// When the cache does not answer, the posts are counted at once.
/// </summary>
public sealed partial class TopicActivityCache(
    BlogsDbContext db, ITopicActivity activity, IDistributedCache cache, TimeProvider time, ILogger<TopicActivityCache> logger)
{
    /// <summary>How long the numbers are given: a new post changes the order this much later at most.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    /// <summary>The key of the cached numbers.</summary>
    public const string Key = "blogs:topic-activity";

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    /// <summary>The posts by topic; a topic without posts in the period is missing.</summary>
    public async Task<IReadOnlyDictionary<Guid, int>> GetAsync(CancellationToken ct)
    {
        var cached = true;
        try
        {
            if (await cache.GetAsync(Key, ct) is { } bytes
                && JsonSerializer.Deserialize<Stored>(bytes, _json) is { } stored
                && stored.ExpiresAt > time.GetUtcNow())
            {
                return stored.Posts;
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogCacheFailed(logger, exception);
            cached = false;
        }

        var now = time.GetUtcNow();
        var topics = await db.Subsites.AsNoTracking()
            .Where(s => s.Type == SubsiteType.Topic && !s.HiddenByAdmin)
            .Select(s => s.Id)
            .ToListAsync(ct);
        var posts = await activity.PostCountsAsync(topics, now - TopicCatalogRules.ActivityPeriod, ct);
        if (cached)
        {
            try
            {
                await cache.SetAsync(
                    Key,
                    JsonSerializer.SerializeToUtf8Bytes(new Stored(now + Lifetime, posts), _json),
                    new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = Lifetime },
                    ct);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogCacheFailed(logger, exception);
            }
        }

        return posts;
    }

    private sealed record Stored(DateTimeOffset ExpiresAt, IReadOnlyDictionary<Guid, int> Posts);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The cache of the topics' activity failed; counting the posts.")]
    private static partial void LogCacheFailed(ILogger logger, Exception exception);
}
