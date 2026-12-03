using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Moderation.Contracts;
using Platform.Modules.Posts.Contracts;

namespace Platform.Modules.Moderation;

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

        return topicId is { } topic
            && await staff.IsStaffAsync(topic, account, ct)
            && await restrictions.ContentBlockedAsync(account, ct) is null;
    }

    private static Guid? AccountOf(ClaimsPrincipal user) =>
        Guid.TryParse((user.FindFirst("sub") ?? user.FindFirst(ClaimTypes.NameIdentifier))?.Value, out var id)
            ? id
            : null;
}
