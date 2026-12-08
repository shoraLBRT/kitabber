namespace Platform.Modules.Posts.Contracts;

/// <summary>
/// How much an author has published (E13-09, ADR-0218): the Moderation module tells a new account by it, as it does for
/// the premoderation of the first posts (E15-09, ADR-0188). The Posts module counts over its own tables.
/// </summary>
public interface IAuthorPosts
{
    /// <summary>The posts of <paramref name="accountId"/> published now, reposts aside.</summary>
    Task<int> PublishedCountAsync(Guid accountId, CancellationToken cancellationToken);
}
