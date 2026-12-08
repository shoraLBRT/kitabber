using Microsoft.EntityFrameworkCore;
using Platform.Modules.Posts.Contracts;

namespace Platform.Modules.Posts;

/// <summary><see cref="ITopicActivity"/> over the schema <c>posts</c> (E14-05, ADR-0220).</summary>
internal sealed class TopicActivity(PostsDbContext db, IEnumerable<IFeedExclusionSource> exclusionSources) : ITopicActivity
{
    public async Task<IReadOnlyDictionary<Guid, int>> PostCountsAsync(
        IReadOnlyCollection<Guid> topicIds, DateTimeOffset since, CancellationToken cancellationToken)
    {
        if (topicIds.Count == 0)
        {
            return new Dictionary<Guid, int>();
        }

        var excluded = await ReaderExclusions.ForGuestAsync(exclusionSources, cancellationToken);
        return await PostRecommendationEndpoints.Open(db, excluded, reader: null)
            .Where(p => topicIds.Contains(p.BlogId) && p.PublishedAt >= since && p.ModerationHeldAt == null)
            .GroupBy(p => p.BlogId)
            .Select(g => new { TopicId = g.Key, Posts = g.Count() })
            .ToDictionaryAsync(t => t.TopicId, t => t.Posts, cancellationToken);
    }
}
