using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Platform.Http;
using Platform.Http.Problems;

namespace Platform.Modules.Posts.Telegram;

/// <summary>An edit of the channel's post offered to its author (E19-11, ADR-0254).</summary>
/// <param name="Title">The title the edit gives the post.</param>
/// <param name="Body">The block document the edit gives the post.</param>
/// <param name="OfferedAt">When the channel's edit was offered.</param>
public sealed record TelegramPostEditView(string? Title, JsonElement Body, DateTimeOffset OfferedAt);

/// <summary>
/// <c>/api/v1/posts/{id}/telegram-edit</c> (E19-11, FR-TG-4, ADR-0254): the edit of the channel waiting for the author of a
/// post they edited on the platform. They read it, apply it — an edit of the post like any other, with its version — or
/// dismiss it and keep their text.
/// </summary>
public sealed class TelegramEditEndpoints : IApiEndpoints
{
    public const string NoOffer = "telegram_edit_not_found";

    public void MapV1(IEndpointRouteBuilder v1)
    {
        var edit = v1.MapGroup("/posts/{id:guid}/telegram-edit").WithTags("Posts").RequireAuthorization();
        edit.MapGet("", GetAsync)
            .Produces<TelegramPostEditView>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetTelegramPostEdit")
            .WithSummary("The edit of the channel's post offered to the author instead of overwriting their own");
        edit.MapPost("/apply", ApplyAsync)
            .RequiresUnrestrictedAccount()
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("ApplyTelegramPostEdit")
            .WithSummary("Applies the offered edit of the channel to the post as a new version");
        edit.MapDelete("", DismissAsync)
            .AllowedWhileRestricted("Dismissing an offer keeps the post as it is.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("DismissTelegramPostEdit")
            .WithSummary("Dismisses the offered edit of the channel: the post keeps the author's text");
    }

    private static async Task<IResult> GetAsync(Guid id, ClaimsPrincipal user, PostsDbContext db, CancellationToken ct)
    {
        var (_, sync, problem) = await OfferAsync(id, user, db, ct);
        return problem ?? TypedResults.Ok(new TelegramPostEditView(
            sync!.OfferedTitle, JsonDocument.Parse(sync.OfferedBody!).RootElement.Clone(), sync.OfferedAt!.Value));
    }

    private static async Task<IResult> ApplyAsync(
        Guid id,
        ClaimsPrincipal user,
        PostsDbContext db,
        TelegramEditOffers edits,
        FeedPageCache feed,
        TimeProvider time,
        CancellationToken ct)
    {
        var (post, sync, problem) = await OfferAsync(id, user, db, ct);
        if (problem is not null)
        {
            return problem;
        }

        var now = time.GetUtcNow();
        var (title, body) = (sync!.OfferedTitle, sync.OfferedBody!);
        await edits.EndOfferAsync(sync, now, ct);
        var verdict = await edits.ApplyAsync(sync, post!, title, body, now, ct);
        if (verdict.IsRejected)
        {
            return PostSpam.Refusal(verdict);
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ApiProblems.Conflict(PostEndpoints.RevisionConflictCode, "The post changed meanwhile.");
        }

        await feed.InvalidateAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> DismissAsync(
        Guid id, ClaimsPrincipal user, PostsDbContext db, TelegramEditOffers edits, TimeProvider time, CancellationToken ct)
    {
        var (_, sync, problem) = await OfferAsync(id, user, db, ct);
        if (problem is not null)
        {
            return problem;
        }

        await edits.EndOfferAsync(sync!, time.GetUtcNow(), ct);
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<(Post? Post, TelegramPostSync? Sync, IResult? Problem)> OfferAsync(
        Guid id, ClaimsPrincipal user, PostsDbContext db, CancellationToken ct)
    {
        if (PostEndpoints.AccountOf(user) is not { } account)
        {
            return (null, null, TypedResults.Unauthorized());
        }

        var post = await db.Posts.SingleOrDefaultAsync(p => p.Id == id, ct);
        if (PostEndpoints.ChangeProblem(post, account) is { } refused)
        {
            return (null, null, refused);
        }

        var sync = await db.TelegramPostSyncs.SingleOrDefaultAsync(s => s.PostId == id && s.OfferedBody != null, ct);
        return sync is null
            ? (null, null, ApiProblems.NotFound(NoOffer, "No edit of the channel waits for this post."))
            : (post, sync, null);
    }
}
