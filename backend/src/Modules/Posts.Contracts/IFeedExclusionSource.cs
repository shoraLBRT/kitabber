namespace Platform.Modules.Posts.Contracts;

/// <summary>
/// What one reader keeps out of their feeds (ADR-0089): posts they hid, blogs and topics they hid, and authors they
/// blocked. An empty set is an empty list.
/// </summary>
/// <param name="Posts">The posts the reader hid from feeds (E11-07).</param>
/// <param name="Blogs">The blogs and topics the reader hid from feeds (E11-07).</param>
/// <param name="Authors">The accounts the reader blocked (E11-06).</param>
public sealed record FeedExclusions(
    IReadOnlyCollection<Guid> Posts,
    IReadOnlyCollection<Guid> Blogs,
    IReadOnlyCollection<Guid> Authors)
{
    /// <summary>
    /// The posts among <see cref="Posts"/> that no one may read at all, blocked on a request of an authority (ADR-0191):
    /// their cards embedded in other posts are hidden too (#563), while a post only kept out of the feeds stays shown in
    /// a card, as it is by its link.
    /// </summary>
    public IReadOnlyCollection<Guid> Unavailable { get; init; } = [];

    /// <summary>
    /// The accounts whose posts are kept out also when they are only the co-author (E07-13, ADR-0232): those the reader
    /// blocked. The authors hidden from guests (ADR-0128) are not among them: who sees a post is its author's choice.
    /// </summary>
    public IReadOnlyCollection<Guid> CoAuthors { get; init; } = [];

    /// <summary>Nothing is kept out.</summary>
    public static FeedExclusions None { get; } = new([], [], []);

    /// <summary>Everything either set keeps out.</summary>
    public FeedExclusions Union(FeedExclusions other) =>
        new(
            [.. Posts.Union(other.Posts)],
            [.. Blogs.Union(other.Blogs)],
            [.. Authors.Union(other.Authors)])
        {
            Unavailable = [.. Unavailable.Union(other.Unavailable)],
            CoAuthors = [.. CoAuthors.Union(other.CoAuthors)],
        };
}

/// <summary>
/// A source of what a reader keeps out of their feeds (ADR-0089), such as the black list (E11-06) or the hidden posts
/// and topics (E11-07). The module that owns the list implements it over its own tables and registers it; the feeds of
/// the Posts module ask every registered source and leave out what any of them names. With no source, nothing is left
/// out.
/// </summary>
public interface IFeedExclusionSource
{
    /// <summary>What <paramref name="accountId"/> keeps out of their feeds.</summary>
    Task<FeedExclusions> ForReaderAsync(Guid accountId, CancellationToken cancellationToken);

    /// <summary>
    /// What a guest does not see in the feeds, such as the posts of hidden profiles that are not shown to everyone
    /// (E04-10, ADR-0128); nothing by default.
    /// </summary>
    Task<FeedExclusions> ForGuestAsync(CancellationToken cancellationToken) => Task.FromResult(FeedExclusions.None);
}
