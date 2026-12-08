namespace Platform.Modules.Posts.Contracts;

/// <summary>A post as a moderator acts on it (E15-04, ADR-0169): drafts and deleted posts too.</summary>
/// <param name="Id">The post's identifier.</param>
/// <param name="BlogId">The blog (a personal blog or a topic) it is in.</param>
/// <param name="AuthorAccountId">Its author.</param>
/// <param name="Published">Whether it is published.</param>
/// <param name="Deleted">Whether it is deleted (by its author or a moderator).</param>
/// <param name="IsRepost">Whether it is a repost, which is only deleted.</param>
/// <param name="Pinned">Whether it is pinned at the top of its blog (ADR-0126, ADR-0186).</param>
/// <param name="Editorial">Whether it is a material of the platform (E07-14, ADR-0194).</param>
/// <param name="HomePinned">Whether it is pinned at the top of the main feeds (E07-14, ADR-0194).</param>
/// <param name="Warning">The moderation warning over it (E15-06, ADR-0198); <c>null</c> when there is none.</param>
public sealed record ModeratedPost(
    Guid Id,
    Guid BlogId,
    Guid AuthorAccountId,
    bool Published,
    bool Deleted,
    bool IsRepost,
    bool Pinned = false,
    bool Editorial = false,
    bool HomePinned = false,
    string? Warning = null);

/// <summary>A post under a moderation warning (E15-06, ADR-0198), as the moderators' list shows it.</summary>
/// <param name="Id">The post's identifier.</param>
/// <param name="BlogId">The blog (a personal blog or a topic) it is in.</param>
/// <param name="AuthorAccountId">Its author.</param>
/// <param name="Title">Its title; <c>null</c> for a post without one.</param>
/// <param name="Published">Whether it is published now: a post taken off keeps its warning.</param>
/// <param name="Warning">The explanation the warning gives.</param>
/// <param name="WarnedAt">When the warning was put or its text last changed.</param>
public sealed record WarnedPost(
    Guid Id,
    Guid BlogId,
    Guid AuthorAccountId,
    string? Title,
    bool Published,
    string Warning,
    DateTimeOffset WarnedAt);

/// <summary>The limits of the moderation warning over a post (E15-06, ADR-0198).</summary>
public static class ModerationWarnings
{
    /// <summary>The longest explanation a moderator writes in the warning, in characters.</summary>
    public const int MaxLength = 500;
}

/// <summary>A post the editorial staff marked or pinned on the main feeds (E07-14, ADR-0194), as their list shows it.</summary>
/// <param name="Id">The post's identifier.</param>
/// <param name="BlogId">The blog (a personal blog or a topic) it is in.</param>
/// <param name="AuthorAccountId">Its author.</param>
/// <param name="Title">Its title; <c>null</c> for a post without one.</param>
/// <param name="Published">Whether it is published now: a post taken off stays marked, out of every feed.</param>
/// <param name="EditorialAt">When it was marked a material of the platform; <c>null</c> when it is not one.</param>
/// <param name="HomePinnedAt">When it was pinned on the main feeds; <c>null</c> when it is not pinned there.</param>
public sealed record EditorialPost(
    Guid Id,
    Guid BlogId,
    Guid AuthorAccountId,
    string? Title,
    bool Published,
    DateTimeOffset? EditorialAt,
    DateTimeOffset? HomePinnedAt);

/// <summary>
/// What the Moderation module does to a post (E15-04, ADR-0169): the Posts module implements it over its own tables,
/// with the same events and cache invalidation as the author's own actions, so search and the feeds follow. Who may act
/// is the Moderation module's check; each method changes nothing and answers <c>false</c> when the post is not in a
/// state the action applies to.
/// </summary>
public interface IPostModeration
{
    /// <summary>The post <paramref name="postId"/>, deleted or not; <c>null</c> when there is none.</summary>
    Task<ModeratedPost?> FindAsync(Guid postId, CancellationToken cancellationToken);

    /// <summary>
    /// Takes the published post off (ADR-0155) and holds it: the author's draft, which the author cannot publish until
    /// <see cref="ReleaseAsync"/>.
    /// </summary>
    Task<bool> HoldAsync(Guid postId, CancellationToken cancellationToken);

    /// <summary>Lets the author publish the held post again and publishes it, unless it was deleted meanwhile.</summary>
    Task<bool> ReleaseAsync(Guid postId, CancellationToken cancellationToken);

    /// <summary>Deletes the post softly, as its author would.</summary>
    Task<bool> DeleteAsync(Guid postId, CancellationToken cancellationToken);

    /// <summary>Brings back a post deleted softly.</summary>
    Task<bool> RestoreAsync(Guid postId, CancellationToken cancellationToken);

    /// <summary>
    /// Moves the post into <paramref name="blogId"/>; <paramref name="barredBlogId"/> is the blog its author may not
    /// move it back into (the topic it was removed from), <c>null</c> to lift the bar.
    /// </summary>
    Task<bool> MoveAsync(Guid postId, Guid blogId, Guid? barredBlogId, CancellationToken cancellationToken);

    /// <summary>
    /// Pins the published post at the top of its blog, taking the pin off the one pinned there before
    /// (<paramref name="pinned"/> <c>true</c>), or takes its pin off (E11-09, ADR-0186). <c>false</c> for a deleted post
    /// and, to pin, for one not published.
    /// </summary>
    Task<bool> PinAsync(Guid postId, bool pinned, CancellationToken cancellationToken);

    /// <summary>
    /// Marks the post a material of the platform or takes the mark off (E07-14, ADR-0194). <c>false</c> for a deleted
    /// post and, to mark, for a repost.
    /// </summary>
    Task<bool> MarkEditorialAsync(Guid postId, bool editorial, CancellationToken cancellationToken);

    /// <summary>
    /// Puts the moderation warning <paramref name="warning"/> over the post, replacing the one there, or takes it off
    /// (<c>null</c>) (E15-06, ADR-0198). <c>false</c> for a deleted post and, to warn, for a repost.
    /// </summary>
    Task<bool> WarnAsync(Guid postId, string? warning, CancellationToken cancellationToken);

    /// <summary>
    /// Pins the published post at the top of the main feeds, taking the pin off the one pinned there before
    /// (<paramref name="pinned"/> <c>true</c>), or takes its pin off (E07-14, ADR-0194). <c>false</c> for a deleted post
    /// and, to pin, for one not published or a repost.
    /// </summary>
    Task<bool> PinOnHomeAsync(Guid postId, bool pinned, CancellationToken cancellationToken);

    /// <summary>
    /// The posts marked a material of the platform, newest mark first, with the post pinned on the main feeds among them
    /// (marked or not); deleted posts are left out. At most <paramref name="limit"/> marked posts.
    /// </summary>
    Task<IReadOnlyList<EditorialPost>> EditorialAsync(int limit, CancellationToken cancellationToken);

    /// <summary>
    /// The posts under a moderation warning, newest warning first; deleted posts are left out. At most
    /// <paramref name="limit"/>.
    /// </summary>
    Task<IReadOnlyList<WarnedPost>> WarnedAsync(int limit, CancellationToken cancellationToken);

    /// <summary>
    /// Drops the cached pages of the feeds, whose cards show the best comment of a post: a moderator's sanction on a
    /// comment is seen there at once (E15-04b, ADR-0225).
    /// </summary>
    Task RefreshFeedsAsync(CancellationToken cancellationToken);

    /// <summary>Erases the post for good: deleted, with its title, text, cover and versions gone.</summary>
    Task<bool> PurgeAsync(Guid postId, CancellationToken cancellationToken);
}
