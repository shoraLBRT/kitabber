namespace Platform.Modules.Posts.Contracts;

/// <summary>
/// How lively the topics are (E14-05, ADR-0220), for the catalogue of the Blogs module: the Posts module counts over its
/// own tables, so the catalogue never reads the schema <c>posts</c>.
/// </summary>
public interface ITopicActivity
{
    /// <summary>
    /// How many posts of each of <paramref name="topicIds"/> published since <paramref name="since"/> a guest finds in the
    /// topic's feed: without reposts and without the posts every <see cref="IFeedExclusionSource"/> keeps from guests, such
    /// as those moderation holds, blocks or takes out of the feeds. A topic without such posts is missing in the result.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, int>> PostCountsAsync(
        IReadOnlyCollection<Guid> topicIds, DateTimeOffset since, CancellationToken cancellationToken);
}
