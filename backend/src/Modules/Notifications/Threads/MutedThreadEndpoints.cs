using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Platform.Http;
using Platform.Http.Problems;
using Platform.Modules.Posts.Contracts;

namespace Platform.Modules.Notifications.Threads;

/// <summary>Whether the signed-in account unsubscribed from the comments of a post (E12-08, ADR-0214).</summary>
/// <param name="Muted"><c>true</c> when its new comments notify the account of nothing.</param>
public sealed record ThreadMuteView(bool Muted);

/// <summary>
/// «Отписаться от треда» (E12-08, FR-NOTIFY, ADR-0214): the signed-in account turns the notifications of the comments of one
/// post off and on again. Both writes may be repeated. No one reads or changes another's.
/// </summary>
public sealed class MutedThreadEndpoints : IApiEndpoints
{
    public const string PostNotFoundCode = "notifications.post_not_found";

    public void MapV1(IEndpointRouteBuilder v1)
    {
        var thread = v1.MapGroup("/notifications/me/muted-threads/{postId:guid}").WithTags("Notifications")
            .RequireAuthorization();
        thread.MapGet("/", GetAsync)
            .Produces<ThreadMuteView>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("GetOwnMutedThread")
            .WithSummary("Whether the signed-in account unsubscribed from the comments of a post");
        thread.MapPut("/", PutAsync)
            .AllowedWhileRestricted("Choosing one's own notifications is part of reading.")
            .Produces<ThreadMuteView>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("MuteOwnThread")
            .WithSummary("Unsubscribes the signed-in account from the comments of a published post");
        thread.MapDelete("/", DeleteAsync)
            .AllowedWhileRestricted("Choosing one's own notifications is part of reading.")
            .Produces<ThreadMuteView>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("UnmuteOwnThread")
            .WithSummary("Brings the notifications of the comments of a post back to the signed-in account");
    }

    private static async Task<IResult> GetAsync(
        Guid postId, ClaimsPrincipal user, HttpContext http, NotificationsDbContext db, CancellationToken ct)
    {
        if (AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        http.Response.Headers.CacheControl = "private, no-store";
        return TypedResults.Ok(new ThreadMuteView(
            await db.MutedThreads.AnyAsync(m => m.AccountId == account && m.PostId == postId, ct)));
    }

    private static async Task<IResult> PutAsync(
        Guid postId, ClaimsPrincipal user, NotificationsDbContext db, IPostDirectory posts, TimeProvider time, CancellationToken ct)
    {
        if (AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        if (await posts.FindPublishedAsync(postId, ct) is null)
        {
            return ApiProblems.NotFound(PostNotFoundCode);
        }

        await db.Database.ExecuteSqlAsync(
            $"""
             INSERT INTO notifications.muted_threads (account_id, post_id, muted_at)
             VALUES ({account}, {postId}, {time.GetUtcNow()})
             ON CONFLICT (account_id, post_id) DO NOTHING
             """,
            ct);
        return TypedResults.Ok(new ThreadMuteView(true));
    }

    // The post is not asked about: a mute of a post taken off since can still be removed.
    private static async Task<IResult> DeleteAsync(
        Guid postId, ClaimsPrincipal user, NotificationsDbContext db, CancellationToken ct)
    {
        if (AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        await db.MutedThreads.Where(m => m.AccountId == account && m.PostId == postId).ExecuteDeleteAsync(ct);
        return TypedResults.Ok(new ThreadMuteView(false));
    }

    // The account of a signed-in request: the sub claim of the access token (FR-ID-2).
    private static Guid? AccountOf(ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true
        && Guid.TryParse((user.FindFirst("sub") ?? user.FindFirst(ClaimTypes.NameIdentifier))?.Value, out var id)
            ? id
            : null;
}
