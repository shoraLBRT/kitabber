using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Platform.Http;
using Platform.Http.Pagination;
using Platform.Http.Problems;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Comments.Contracts;
using Platform.Modules.Media.Contracts;
using Platform.Modules.Posts.Contracts;

namespace Platform.Modules.Reactions;

/// <summary>A row of the list of those who reacted (E10-04, ADR-0129): the person by their personal blog, and their reaction.</summary>
/// <param name="BlogId">The person's personal blog: the row leads to it.</param>
/// <param name="Name">Its name; <c>null</c> until the owner sets it.</param>
/// <param name="Nickname">Its short address without <c>@</c>; <c>null</c> while it has none.</param>
/// <param name="AvatarSources">The avatar for every screen density (ADR-0040); empty when there is no avatar.</param>
/// <param name="Kind">The code of the person's reaction (ADR-0095).</param>
public sealed record ReactorCard(
    Guid BlogId,
    string? Name,
    string? Nickname,
    IReadOnlyList<ImageSource> AvatarSources,
    string Kind);

/// <summary>The position after the last row of a page: when that reaction was put and by whom.</summary>
/// <param name="ReactedAt">When the reaction of the last row was first put (a change of kind keeps it).</param>
/// <param name="AccountId">Who put it.</param>
public sealed record ReactorListCursor(DateTimeOffset ReactedAt, Guid AccountId);

/// <summary>
/// <c>/api/v1/posts/{postId}/reactors</c> and <c>/api/v1/comments/{id}/reactors</c> (E10-04, FR-REACT, ADR-0129): who
/// reacted to a published post or a shown comment, the newest reactions first, page by page with a cursor (ADR-0006),
/// each by their personal blog like a subscriber (ADR-0099). Open to everyone like the counts, except that a guest gets
/// no list under a post the guest may not read (ADR-0128 §4).
/// </summary>
public sealed class ReactorListEndpoints : IApiEndpoints
{
    public const string SignInRequiredCode = "reactions.sign_in_required";

    public void MapV1(IEndpointRouteBuilder v1)
    {
        v1.MapGet("/posts/{postId:guid}/reactors", PostReactorsAsync)
            .WithTags("Reactions")
            .Produces<CursorPage<ReactorCard>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetPostReactors")
            .WithSummary("Who reacted to a published post, by their personal blogs, the newest reactions first");
        v1.MapGet("/comments/{id:guid}/reactors", CommentReactorsAsync)
            .WithTags("Reactions")
            .Produces<CursorPage<ReactorCard>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetCommentReactors")
            .WithSummary("Who reacted to a comment, by their personal blogs, the newest reactions first");
    }

    private static async Task<IResult> PostReactorsAsync(
        Guid postId,
        [AsParameters] PageQuery query,
        ClaimsPrincipal user,
        ReactionsDbContext db,
        IPostDirectory posts,
        IBlogDirectory blogs,
        CancellationToken ct)
    {
        var page = query.ToRequest<ReactorListCursor>();
        if (await posts.FindPublishedAsync(postId, ct) is not { } post)
        {
            return ApiProblems.NotFound(ReactionEndpoints.PostNotFoundCode);
        }

        return await ClosedToGuestAsync(user, post.AuthorAccountId, blogs, ct)
            ?? TypedResults.Ok(await PageAsync(db, blogs, ReactionTarget.Post, postId, page, ct));
    }

    private static async Task<IResult> CommentReactorsAsync(
        Guid id,
        [AsParameters] PageQuery query,
        ClaimsPrincipal user,
        ReactionsDbContext db,
        ICommentDirectory comments,
        IPostDirectory posts,
        IBlogDirectory blogs,
        CancellationToken ct)
    {
        var page = query.ToRequest<ReactorListCursor>();
        if (await comments.FindShownAsync(id, ct) is not { } comment
            || await posts.FindPublishedAsync(comment.PostId, ct) is not { } post)
        {
            return ApiProblems.NotFound(ReactionEndpoints.CommentNotFoundCode);
        }

        return await ClosedToGuestAsync(user, post.AuthorAccountId, blogs, ct)
            ?? TypedResults.Ok(await PageAsync(db, blogs, ReactionTarget.Comment, id, page, ct));
    }

    // The owner of a hidden profile with «показывать посты всем» off shows guests none of their posts, so neither who
    // reacted to them nor to their comments (ADR-0128 §4, ADR-0129).
    private static async Task<IResult?> ClosedToGuestAsync(
        ClaimsPrincipal user, Guid postAuthor, IBlogDirectory blogs, CancellationToken ct) =>
        AccountOf(user) is null && (await blogs.GuestPrivacyAsync(ct)).AuthorsHiddenFromGuests.Contains(postAuthor)
            ? ApiProblems.Forbidden(SignInRequiredCode, "Автор показывает посты только вошедшим.")
            : null;

    // The newest reactions first; among equal moments the larger account first, so the order is complete (ADR-0006).
    // The key of the table starts with the target, so a page reads only the reactions of that target.
    private static async Task<CursorPage<ReactorCard>> PageAsync(
        ReactionsDbContext db,
        IBlogDirectory blogs,
        ReactionTarget target,
        Guid targetId,
        PageRequest<ReactorListCursor> page,
        CancellationToken ct)
    {
        var rows = db.Reactions.AsNoTracking().Where(r => r.TargetKind == target && r.TargetId == targetId);
        if (page.After is { } after)
        {
            rows = rows.Where(r => EF.Functions.LessThan(
                ValueTuple.Create(r.CreatedAt, r.AccountId), ValueTuple.Create(after.ReactedAt, after.AccountId)));
        }

        var fetched = await rows
            .OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.AccountId)
            .Select(r => new Row { AccountId = r.AccountId, Kind = r.Kind, ReactedAt = r.CreatedAt })
            .Take(page.FetchCount)
            .ToListAsync(ct);
        var rowsPage = page.ToPage(fetched, r => new ReactorListCursor(r.ReactedAt, r.AccountId));

        // Every account has a personal blog from its creation (ADR-0099 §3); one without it has nothing to show, and
        // the cursor still moves past it.
        var cards = (await blogs.CardsAsync([], [.. rowsPage.Items.Select(r => r.AccountId)], ct))
            .Where(c => c.Kind == BlogKind.Personal && c.OwnerAccountId is not null)
            .ToDictionary(c => c.OwnerAccountId!.Value);
        return new CursorPage<ReactorCard>(
            [
                .. rowsPage.Items
                    .Where(r => cards.ContainsKey(r.AccountId))
                    .Select(r => new ReactorCard(
                        cards[r.AccountId].Id,
                        cards[r.AccountId].Name,
                        cards[r.AccountId].Nickname,
                        cards[r.AccountId].AvatarSources,
                        ReactionKinds.CodeOf(r.Kind))),
            ],
            rowsPage.NextCursor);
    }

    // Member-initialised, not positional: EF projects it in SQL.
    private sealed class Row
    {
        public Guid AccountId { get; init; }

        public ReactionKind Kind { get; init; }

        public DateTimeOffset ReactedAt { get; init; }
    }

    // The account of a signed-in request: the sub claim of the access token (FR-ID-2).
    private static Guid? AccountOf(ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true
        && Guid.TryParse((user.FindFirst("sub") ?? user.FindFirst(ClaimTypes.NameIdentifier))?.Value, out var id)
            ? id
            : null;
}
