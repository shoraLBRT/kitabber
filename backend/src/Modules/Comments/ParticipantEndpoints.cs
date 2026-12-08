using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Platform.Http;
using Platform.Http.Problems;
using Platform.Http.RateLimiting;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Posts.Contracts;
using Platform.Modules.Preferences.Contracts;

namespace Platform.Modules.Comments;

/// <summary>A person of a discussion the comment form's suggestion offers to mention (E09-11, ADR-0165).</summary>
/// <param name="BlogId">Their personal blog: the id a mention holds.</param>
/// <param name="Name">The blog's name; <c>null</c> until the owner sets it.</param>
/// <param name="Nickname">The short address without <c>@</c>; <c>null</c> until the owner sets it.</param>
public sealed record ParticipantView(Guid BlogId, string? Name, string? Nickname);

/// <summary>
/// <c>/api/v1/posts/{postId}/participants</c> (E09-11, ADR-0165): the people of the discussion under a published post
/// for the suggestion of the comment form, before the search of blogs — the post's author first, then the authors of
/// the comments, the one who wrote last first. The reader, the people the reader blocked and the authors of deleted and
/// guest comments are not offered. <c>q</c>, what was typed after <c>@</c>, keeps those whose name has a word or whose
/// nickname begins with it, in any case. Only a signed-in account asks, within <see cref="Policy"/>.
/// </summary>
public sealed class ParticipantEndpoints : IApiEndpoints
{
    public const string PostNotFoundCode = "comments.post_not_found";

    /// <summary>The people one answer gives unless the read asks for fewer.</summary>
    public const int DefaultLimit = 8;

    /// <summary>The most people one answer gives.</summary>
    public const int MaxLimit = 20;

    /// <summary>The comment authors read, the latest first: a discussion this wide offers its latest ones.</summary>
    public const int MaxAuthorsRead = 200;

    /// <summary>The longest <c>q</c> that is followed: as long as the suggestion's query.</summary>
    public const int MaxQueryLength = 64;

    /// <summary>The rate limit of <c>GET /api/v1/posts/{postId}/participants</c>: per account.</summary>
    public const string Policy = "comments.participants";

    /// <summary>Sixty queries a minute per account: typing a mention with the suggestion's pause asks far fewer.</summary>
    public static RateLimitPolicy PolicyDefaults { get; } = new(60, TimeSpan.FromMinutes(1));

    public void MapV1(IEndpointRouteBuilder v1)
    {
        v1.MapGroup("/posts/{postId:guid}/participants").WithTags("Comments")
            .MapGet("/", GetAsync)
            .RequireAuthorization()
            .WithRateLimit(Policy)
            .Produces<IReadOnlyList<ParticipantView>>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status451UnavailableForLegalReasons)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .WithName("GetPostParticipants")
            .WithSummary("The people of the discussion under a post to mention: its author, then the latest commenters");
    }

    /// <summary>Whether <paramref name="view"/> answers <paramref name="query"/>: a word of its name or its nickname begins so.</summary>
    public static bool Matches(ParticipantView view, string query)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(query);
        return query.Length == 0
            || view.Nickname?.StartsWith(query, StringComparison.OrdinalIgnoreCase) == true
            || (view.Name ?? string.Empty)
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Any(word => word.StartsWith(query, StringComparison.OrdinalIgnoreCase));
    }

    private static async Task<IResult> GetAsync(
        Guid postId,
        [FromQuery] string? q,
        [FromQuery] int? limit,
        ClaimsPrincipal user,
        CommentsDbContext db,
        IPostDirectory posts,
        IBlogDirectory blogs,
        IBlockList blocks,
        CancellationToken ct)
    {
        if (CommentEndpoints.AccountOf(user) is not { } reader)
        {
            return TypedResults.Unauthorized();
        }

        var query = (q ?? string.Empty).Trim().TrimStart('@');
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (limit is < 1 or > MaxLimit)
        {
            errors["limit"] = [$"Число людей — от 1 до {MaxLimit}."];
        }

        if (query.Length > MaxQueryLength)
        {
            errors["q"] = [$"Запрос не длиннее {MaxQueryLength} символов."];
        }

        if (errors.Count > 0)
        {
            return ApiProblems.Validation(errors);
        }

        if (await posts.FindPublishedAsync(postId, ct) is not { } post)
        {
            return await CommentEndpoints.PostMissingAsync(posts, postId, PostNotFoundCode, ct);
        }

        var authors = await db.Comments.AsNoTracking()
            .Where(c => c.PostId == postId && c.Kind == CommentKind.Native && c.DeletedAt == null
                && c.AuthorAccountId != null)
            .GroupBy(c => c.AuthorAccountId!.Value)
            .Select(g => new { Account = g.Key, Last = g.Max(c => c.CreatedAt) })
            .OrderByDescending(a => a.Last)
            .Take(MaxAuthorsRead)
            .Select(a => a.Account)
            .ToListAsync(ct);
        var blocked = await blocks.BlockedByAsync(reader, ct);
        List<Guid> accounts =
        [
            .. new[] { post.AuthorAccountId }.Concat(authors)
                .Distinct()
                .Where(account => account != reader && !blocked.Contains(account)),
        ];
        if (accounts.Count == 0)
        {
            return TypedResults.Ok(Array.Empty<ParticipantView>());
        }

        var personal = (await blogs.CardsAsync([], accounts, ct))
            .Where(c => c.Kind == BlogKind.Personal && c.OwnerAccountId is not null)
            .GroupBy(c => c.OwnerAccountId!.Value)
            .ToDictionary(g => g.Key, g => g.First());
        return TypedResults.Ok(
            accounts
                .Where(personal.ContainsKey)
                .Select(account => personal[account])
                .Select(card => new ParticipantView(card.Id, card.Name, card.Nickname))
                .Where(view => Matches(view, query))
                .Take(limit ?? DefaultLimit)
                .ToList());
    }
}
