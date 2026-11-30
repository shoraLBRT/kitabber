using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Posts.Contracts;

namespace Platform.Modules.Comments;

/// <summary>
/// Who may write under a post (E05-24, ADR-0150): its author chooses everyone, only the subscribers of their personal
/// blog, or no one. The author always may; what is already written stays shown. The choice comes from the Posts module
/// through <see cref="IPostDirectory"/> and the subscription from <see cref="IBlogSubscriptions"/>, so neither schema is
/// read here.
/// </summary>
public static class CommentPermissions
{
    /// <summary>The name of a closed form in the API: the post takes no comments from anyone but its author.</summary>
    public const string Nobody = "nobody";

    /// <summary>The name of a closed form in the API: the post takes comments only from the author's subscribers.</summary>
    public const string Subscribers = "subscribers";

    /// <summary>
    /// The name of a closed form in the API for one reader only: the post's author blocked them (E11-06, ADR-0091,
    /// ADR-0166). Only the reader's own answer (<c>/comments/mine</c>) says it, never the tree that everyone reads.
    /// </summary>
    public const string Blocked = "blocked";

    /// <summary>
    /// Why <paramref name="accountId"/> (<c>null</c> for a guest) may not write under <paramref name="post"/>:
    /// <see cref="Nobody"/> or <see cref="Subscribers"/>; <c>null</c> when they may. <paramref name="subscribed"/> tells
    /// whether they are subscribed to the author's personal blog.
    /// </summary>
    public static string? ClosedFor(PostSummary post, Guid? accountId, bool subscribed)
    {
        ArgumentNullException.ThrowIfNull(post);
        return accountId == post.AuthorAccountId ? null
            : post.CommentPolicy switch
            {
                PostCommentPolicy.Nobody => Nobody,
                PostCommentPolicy.Subscribers when !subscribed => Subscribers,
                _ => null,
            };
    }

    /// <summary>
    /// <see cref="ClosedFor"/> with the subscription asked only when it matters: a post for subscribers, read by someone
    /// signed in who is not its author.
    /// </summary>
    public static async Task<string?> ClosedAsync(
        PostSummary post,
        Guid? accountId,
        IBlogDirectory blogs,
        IBlogSubscriptions subscriptions,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(post);
        ArgumentNullException.ThrowIfNull(blogs);
        ArgumentNullException.ThrowIfNull(subscriptions);
        var subscribed = false;
        if (post.CommentPolicy == PostCommentPolicy.Subscribers && accountId is { } account
            && account != post.AuthorAccountId)
        {
            var own = (await blogs.CardsAsync([], [post.AuthorAccountId], cancellationToken))
                .FirstOrDefault(c => c.Kind == BlogKind.Personal && c.OwnerAccountId == post.AuthorAccountId);
            subscribed = own is not null && await subscriptions.IsSubscribedAsync(account, own.Id, cancellationToken);
        }

        return ClosedFor(post, accountId, subscribed);
    }
}
