using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Moderation.Contracts;
using Platform.Modules.Posts.Contracts;

namespace Platform.Modules.Moderation;

/// <summary>By which right an account moderates the comments of a post (E15-04b, ADR-0225).</summary>
public enum CommentRight
{
    None,

    /// <summary>It runs the topic of the post: its owner or an appointed moderator.</summary>
    Topic,

    /// <summary>It moderates the platform.</summary>
    Platform,
}

/// <summary>
/// Who may use a right of a topic moderator on a post (E11-09, ADR-0186): a platform moderator and above everywhere (the
/// policy of the right, ADR-0168), the owner and the appointed moderators of a topic (<see cref="ITopicStaff"/>) in that
/// topic only and while no general ban holds on them. The topic is the post's blog, or, to lift a removal from a topic,
/// the topic the post was removed from.
/// </summary>
public sealed class TopicAccess(
    IAuthorizationService authorization,
    ITopicStaff staff,
    IAccountRestrictions restrictions,
    IPostModeration posts,
    ModerationDbContext db)
{
    /// <summary>
    /// Whether <paramref name="user"/> may use <paramref name="permission"/> on the post <paramref name="postId"/>;
    /// <paramref name="lifting"/> takes the topic of the removal from a topic that holds on it. A post that does not exist
    /// is let through, for the action to answer that it is not found.
    /// </summary>
    public async Task<bool> AllowsAsync(
        ClaimsPrincipal user, string permission, Guid postId, bool lifting, CancellationToken ct)
    {
        if ((await authorization.AuthorizeAsync(user, Permissions.Policy(permission))).Succeeded)
        {
            return true;
        }

        if (AccountOf(user) is not { } account)
        {
            return false;
        }

        Guid? topicId;
        if (lifting)
        {
            topicId = await db.Sanctions.AsNoTracking()
                .Where(s => s.PostId == postId && s.Kind == SanctionKinds.TopicRemoval && s.LiftedAt == null)
                .Select(s => s.FromBlogId)
                .SingleOrDefaultAsync(ct);
        }
        else
        {
            var post = await posts.FindAsync(postId, ct);
            if (post is null)
            {
                return true;
            }

            topicId = post.BlogId;
        }

        return topicId is { } topic && await IsStaffAsync(topic, account, ct);
    }

    /// <summary>
    /// By which right <paramref name="user"/> deletes comments and hides their threads under a post of the topic
    /// <paramref name="topicId"/> (<c>null</c>: not in a topic), <see cref="Permissions.TopicCommentsDelete"/>.
    /// </summary>
    public async Task<CommentRight> OnCommentsAsync(ClaimsPrincipal user, Guid? topicId, CancellationToken ct) =>
        (await authorization.AuthorizeAsync(user, Permissions.Policy(Permissions.TopicCommentsDelete))).Succeeded
            ? CommentRight.Platform
            : topicId is { } topic && AccountOf(user) is { } account && await IsStaffAsync(topic, account, ct)
                ? CommentRight.Topic
                : CommentRight.None;

    // A topic moderator is an ordinary account: a general ban takes the right away.
    private async Task<bool> IsStaffAsync(Guid topicId, Guid account, CancellationToken ct) =>
        await staff.IsStaffAsync(topicId, account, ct)
        && await restrictions.ContentBlockedAsync(account, ct) is null;

    private static Guid? AccountOf(ClaimsPrincipal user) =>
        Guid.TryParse((user.FindFirst("sub") ?? user.FindFirst(ClaimTypes.NameIdentifier))?.Value, out var id)
            ? id
            : null;
}
