using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Platform.Http;
using Platform.Http.Problems;
using Platform.Modules.Blogs.Contracts;

namespace Platform.Modules.Achievements;

/// <summary>An achievement in a profile's showcase (ADR-0260).</summary>
/// <param name="Key">The stable name of the rule, such as <c>first-post</c>.</param>
/// <param name="Title">The name a reader sees.</param>
/// <param name="Description">What it was given for.</param>
/// <param name="AwardedAt">When the person earned it.</param>
public sealed record AchievementView(string Key, string Title, string Description, DateTimeOffset AwardedAt);

/// <summary>The achievements of a personal blog's owner, in the showcase's order; empty while they earned none.</summary>
public sealed record AchievementsView(IReadOnlyList<AchievementView> Items);

/// <summary>
/// <c>/api/v1/achievements</c> (E16-14, FR-PROFILE, ADR-0260): the showcase of a personal blog — what its owner earned.
/// A personal section: only the blog's owner sees it (spec: «Личные разделы»); a guest gets 401, another account 403.
/// </summary>
public sealed class AchievementEndpoints : IApiEndpoints
{
    public const string BlogNotFoundCode = "achievements.blog_not_found";
    public const string NotOwnerCode = "achievements.not_owner";

    public void MapV1(IEndpointRouteBuilder v1)
    {
        v1.MapGroup("/achievements").WithTags("Achievements")
            .MapGet("/blogs/{blogId:guid}", GetOfBlogAsync)
            .RequireAuthorization()
            .Produces<AchievementsView>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetBlogAchievements")
            .WithSummary("The achievements the owner of a personal blog earned (owner only), in the showcase's order");
    }

    private static async Task<IResult> GetOfBlogAsync(
        Guid blogId, ClaimsPrincipal user, AchievementsDbContext db, IBlogDirectory blogs, CancellationToken ct)
    {
        if (await blogs.FindAsync(blogId, ct) is not { Kind: BlogKind.Personal, OwnerAccountId: { } owner } blog)
        {
            return ApiProblems.NotFound(BlogNotFoundCode, "Такого личного блога нет.");
        }

        var caller = (user.FindFirst("sub") ?? user.FindFirst(ClaimTypes.NameIdentifier))?.Value;
        if (!Guid.TryParse(caller, out var account) || account != owner)
        {
            return ApiProblems.Forbidden(NotOwnerCode, "Ачивки видит только владелец блога.");
        }

        var items = await db.Awards.AsNoTracking()
            .Where(w => w.AccountId == owner)
            .Join(db.Achievements.AsNoTracking(), w => w.AchievementKey, a => a.Key, (w, a) => new { w, a })
            .OrderBy(x => x.a.Position)
            .ThenBy(x => x.w.AwardedAt)
            .Select(x => new AchievementView(x.a.Key, x.a.Title, x.a.Description, x.w.AwardedAt))
            .ToListAsync(ct);
        return TypedResults.Ok(new AchievementsView(items));
    }
}
