using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Platform.Http;
using Platform.Http.Pagination;
using Platform.Http.Problems;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Media.Contracts;
using Platform.Modules.Posts.Contracts;

namespace Platform.Modules.Posts;

/// <summary>A row of the rating of blogs (E14-04, ADR-0206).</summary>
/// <param name="Place">The place, from 1.</param>
/// <param name="PreviousPlace">The place in the period of the same length before; <c>null</c> for a blog that had none.</param>
/// <param name="Rating">The sum of the ratings of the author's posts of the period.</param>
/// <param name="Posts">How many posts of the period there are.</param>
/// <param name="Id">The blog.</param>
/// <param name="Type">Always <c>personal</c>, as in the subscription lists: topics have a list of their own.</param>
/// <param name="Name">The name; <c>null</c> until the owner sets it.</param>
/// <param name="Nickname">The short address without <c>@</c>; <c>null</c> until the owner sets it.</param>
/// <param name="AvatarSources">The avatar for every screen density, narrowest first; empty without an avatar.</param>
/// <param name="Subscribed">The reader is subscribed to it; always <c>false</c> for a guest.</param>
/// <param name="Own">It is the reader's own blog: the row has no «Подписаться».</param>
public sealed record RatedBlogView(
    int Place,
    int? PreviousPlace,
    long Rating,
    int Posts,
    Guid Id,
    string Type,
    string? Name,
    string? Nickname,
    IReadOnlyList<ImageSource> AvatarSources,
    bool Subscribed,
    bool Own);

/// <summary>The position in the rating of blogs: the last place of a page.</summary>
/// <param name="Place">The place.</param>
public sealed record BlogRatingCursor(int Place);

/// <summary>
/// <c>/api/v1/rating/blogs</c> (FR-SEARCH, E14-04, ADR-0206): the places the last pass of
/// <see cref="BlogRatingCalculator"/> stored, page by page with a cursor (ADR-0006), each with the place before. Open to
/// guests; a signed-in reader gets «Подписаться» marked and does not see the blogs they blocked (ADR-0091): the other
/// blogs keep their places.
/// </summary>
public sealed class BlogRatingEndpoints : IApiEndpoints
{
    public void MapV1(IEndpointRouteBuilder v1)
    {
        v1.MapGroup("/rating").WithTags("Rating")
            .MapGet("/blogs", GetAsync)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .WithName("GetBlogRating")
            .WithSummary("The top of personal blogs for a period (month, week) with the change of place, page by page")
            .WithDescription(
                "`period` is `month` (30 days, the default) or `week`, counted back from now. `previousPlace` is the "
                + "place in the period of the same length before it.");
    }

    private static async Task<Ok<CursorPage<RatedBlogView>>> GetAsync(
        string? period,
        [AsParameters] PageQuery query,
        ClaimsPrincipal user,
        HttpContext http,
        PostsDbContext db,
        IBlogDirectory blogs,
        IBlogSubscriptions subscriptions,
        IEnumerable<IFeedExclusionSource> exclusionSources,
        CancellationToken ct)
    {
        period = string.IsNullOrEmpty(period) ? BlogRatingPeriods.Month : period;
        if (!BlogRatingPeriods.IsPeriod(period))
        {
            var problem = new ApiProblemException(
                StatusCodes.Status400BadRequest, ApiErrorCodes.ValidationFailed, "Validation failed");
            problem.Extensions["errors"] = new Dictionary<string, string[]>
            {
                ["period"] = [$"The period must be one of: {string.Join(", ", BlogRatingPeriods.Names)}."],
            };
            throw problem;
        }

        var page = query.ToRequest<BlogRatingCursor>();
        // The answer depends on the reader's subscriptions and black list, so no shared cache keeps it.
        http.Response.Headers.CacheControl = "private, no-store";
        var after = page.After?.Place ?? 0;
        var rows = await db.BlogRatings.AsNoTracking()
            .Where(r => r.Period == period && r.Place > after)
            .OrderBy(r => r.Place)
            .Take(page.FetchCount)
            .ToListAsync(ct);
        var result = page.ToPage(rows, r => new BlogRatingCursor(r.Place));

        var excluded = await ReaderExclusions.ForAsync(user, exclusionSources, ct);
        // A profile hidden since the last pass leaves the rating at once; the next pass closes the gap.
        var hidden = (await blogs.GuestPrivacyAsync(ct)).HiddenBlogs;
        var cards = (await blogs.CardsAsync([], [.. result.Items.Select(r => r.AccountId)], ct))
            .Where(c => c.OwnerAccountId is { } owner && !hidden.Contains(c.Id) && !excluded.Authors.Contains(owner))
            .ToDictionary(c => c.OwnerAccountId!.Value);
        var reader = PostEndpoints.AccountOf(user);
        var subscribed = reader is { } account && cards.Count > 0
            ? await subscriptions.SubscribedAmongAsync(account, [.. cards.Values.Select(c => c.Id)], ct)
            : new HashSet<Guid>();
        return TypedResults.Ok(new CursorPage<RatedBlogView>(
            [
                .. result.Items.Where(r => cards.ContainsKey(r.AccountId)).Select(r =>
                {
                    var card = cards[r.AccountId];
                    return new RatedBlogView(
                        r.Place,
                        r.PreviousPlace,
                        r.Rating,
                        r.Posts,
                        card.Id,
                        "personal",
                        card.Name,
                        card.Nickname,
                        card.AvatarSources,
                        subscribed.Contains(card.Id),
                        r.AccountId == reader);
                }),
            ],
            result.NextCursor));
    }
}
