namespace Platform.Modules.Posts.Contracts;

/// <summary>A post as a moderator acts on it (E15-04, ADR-0169): drafts and deleted posts too.</summary>
/// <param name="Id">The post's identifier.</param>
/// <param name="BlogId">The blog (a personal blog or a topic) it is in.</param>
/// <param name="AuthorAccountId">Its author.</param>
/// <param name="Published">Whether it is published.</param>
/// <param name="Deleted">Whether it is deleted (by its author or a moderator).</param>
/// <param name="IsRepost">Whether it is a repost, which is only deleted.</param>
/// <param name="Pinned">Whether it is pinned at the top of its blog (ADR-0126, ADR-0186).</param>
public sealed record ModeratedPost(
    Guid Id, Guid BlogId, Guid AuthorAccountId, bool Published, bool Deleted, bool IsRepost, bool Pinned = false);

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

    /// <summary>Erases the post for good: deleted, with its title, text, cover and versions gone.</summary>
    Task<bool> PurgeAsync(Guid postId, CancellationToken cancellationToken);
}
