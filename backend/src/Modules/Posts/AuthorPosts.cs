using Microsoft.EntityFrameworkCore;
using Platform.Modules.Posts.Contracts;

namespace Platform.Modules.Posts;

/// <summary><see cref="IAuthorPosts"/> over the schema <c>posts</c> (E13-09, ADR-0218).</summary>
internal sealed class AuthorPosts(PostsDbContext db) : IAuthorPosts
{
    public Task<int> PublishedCountAsync(Guid accountId, CancellationToken cancellationToken) =>
        db.Posts.CountAsync(
            p => p.AuthorAccountId == accountId && p.Status == PostStatus.Published && p.RepostOfPostId == null,
            cancellationToken);
}
