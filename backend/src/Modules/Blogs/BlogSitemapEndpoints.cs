using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Platform.Http;
using Platform.Http.Problems;
using Platform.Modules.Blogs.Contracts;

namespace Platform.Modules.Blogs;

/// <summary>The parts of the sitemap that list blogs and topics (E17-02, ADR-0208).</summary>
/// <param name="Parts">How many parts there are: <c>1 … Parts</c>; 0 without blogs.</param>
public sealed record BlogSitemapView(int Parts);

/// <summary>
/// <c>/api/v1/sitemap/blogs</c> (spec.md §6, E17-02, ADR-0208): the blogs and topics search engines may index, in parts of
/// <see cref="PartSize"/>, for the sitemap the site writes. A part is a run of the rows by id, the open and the closed
/// ones together, so a blog keeps its part when another is hidden; the closed ones are then left out: hidden profiles,
/// blogs their owners closed to search engines (ADR-0228), frozen and erased accounts, topics the administration hid and blogs with neither a name nor a nickname.
/// </summary>
public sealed class BlogSitemapEndpoints : IApiEndpoints
{
    /// <summary>The most blogs of one part; the protocol allows 50 000 addresses in a file.</summary>
    public const int PartSize = 5000;

    public const string PartNotFoundCode = "blogs.sitemap_part_not_found";

    public void MapV1(IEndpointRouteBuilder v1)
    {
        var sitemap = v1.MapGroup("/sitemap/blogs").WithTags("Sitemap");
        sitemap.MapGet("/", IndexAsync)
            .Produces<BlogSitemapView>()
            .WithName("GetBlogSitemap")
            .WithSummary("How many parts the sitemap of blogs and topics has");
        sitemap.MapGet("/{number:int}", PartAsync)
            .Produces<IReadOnlyList<BlogAddress>>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetBlogSitemapPart")
            .WithSummary("The blogs and topics of one part of the sitemap, only those open to guests and search engines");
    }

    private static async Task<IResult> IndexAsync(BlogsDbContext db, CancellationToken ct) =>
        TypedResults.Ok(new BlogSitemapView(await PartsAsync(db, ct)));

    private static async Task<IResult> PartAsync(int number, BlogsDbContext db, CancellationToken ct)
    {
        if (number < 1 || number > await PartsAsync(db, ct))
        {
            return ApiProblems.NotFound(PartNotFoundCode);
        }

        return TypedResults.Ok(await db.Subsites.AsNoTracking()
            .OrderBy(s => s.Id)
            .Skip((number - 1) * PartSize)
            .Take(PartSize)
            .Where(s => (s.Name != null || s.Nickname != null)
                && !s.HiddenProfile && !s.NoIndex && !s.HiddenByAdmin && s.FrozenAt == null && s.ErasedAt == null)
            .OrderBy(s => s.Id)
            .Select(s => new BlogAddress(s.Id, s.Type == SubsiteType.Personal ? "personal" : "topic", s.Nickname))
            .ToListAsync(ct));
    }

    private static async Task<int> PartsAsync(BlogsDbContext db, CancellationToken ct) =>
        (await db.Subsites.CountAsync(ct) + PartSize - 1) / PartSize;
}
