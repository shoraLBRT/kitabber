using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;
using Platform.Http;
using Platform.Http.Problems;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Posts.Contracts;

namespace Platform.Modules.Posts;

/// <summary>A part of the sitemap of posts (E17-02, ADR-0208).</summary>
/// <param name="Month">The month the posts of the part were published in, UTC: <c>2026-11</c>.</param>
/// <param name="Number">The number of the part in its month, from 1.</param>
/// <param name="ModifiedAt">When a post of the month was last published or edited.</param>
public sealed record PostSitemapPart(string Month, int Number, DateTimeOffset ModifiedAt);

/// <summary>A post in a part of the sitemap: what its address is built from and when its text last changed.</summary>
/// <param name="Id">The post's identifier.</param>
/// <param name="Slug">The slug of its address (ADR-0041); <c>null</c> for a post without a title.</param>
/// <param name="Blog">The blog or topic it is in.</param>
/// <param name="ModifiedAt">When its author last changed the text, or else when it was published.</param>
public sealed record SitemapPostView(Guid Id, string? Slug, BlogAddress Blog, DateTimeOffset ModifiedAt);

/// <summary>
/// <c>/api/v1/sitemap/posts</c> (spec.md §6, E17-02, ADR-0208): the posts search engines may index, for the sitemap the
/// site writes. The posts of a month are cut into parts of <see cref="PartSize"/> in the order of publication, so a new
/// post changes only the last part. A part is read by the index of the fresh feed and holds what a guest finds in the
/// feeds: no drafts, deleted, held or blocked posts, nothing of the authors and topics hidden from guests, and no posts of
/// the blogs whose page is closed; nor the posts closed to search engines by their author or their blog (ADR-0228). Reposts are left out: they have no text of their own to index. The list of parts counts
/// every post, so it is cached for <see cref="Lifetime"/>; a part is not cached, and what was hidden leaves it at once.
/// </summary>
public sealed partial class PostSitemapEndpoints : IApiEndpoints
{
    /// <summary>The most posts of one part; the protocol allows 50 000 addresses in a file.</summary>
    public const int PartSize = 5000;

    /// <summary>How late a new part appears in the list at most.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    public const string PartNotFoundCode = "posts.sitemap_part_not_found";

    private const string _cacheKey = "posts:sitemap";
    private const string _monthFormat = "yyyy-MM";

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    public void MapV1(IEndpointRouteBuilder v1)
    {
        var sitemap = v1.MapGroup("/sitemap/posts").WithTags("Sitemap");
        sitemap.MapGet("/", IndexAsync)
            .Produces<IReadOnlyList<PostSitemapPart>>()
            .WithName("GetPostSitemap")
            .WithSummary("The parts of the sitemap of posts, oldest first");
        sitemap.MapGet("/{month}/{number:int}", PartAsync)
            .Produces<IReadOnlyList<SitemapPostView>>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetPostSitemapPart")
            .WithSummary("The posts of one part of the sitemap, only those open to guests and search engines");
    }

    private static async Task<IResult> IndexAsync(
        PostsDbContext db,
        IDistributedCache cache,
        TimeProvider time,
        ILogger<PostSitemapEndpoints> logger,
        CancellationToken ct)
    {
        try
        {
            if (await cache.GetAsync(_cacheKey, ct) is { } bytes
                && JsonSerializer.Deserialize<Stored>(bytes, _json) is { } stored
                && stored.ExpiresAt > time.GetUtcNow())
            {
                return TypedResults.Ok(stored.Parts);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogCacheFailed(logger, exception);
        }

        var parts = await PartsAsync(db, ct);
        try
        {
            await cache.SetAsync(
                _cacheKey,
                JsonSerializer.SerializeToUtf8Bytes(new Stored(time.GetUtcNow() + Lifetime, parts), _json),
                new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = Lifetime },
                ct);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogCacheFailed(logger, exception);
        }

        return TypedResults.Ok(parts);
    }

    private static async Task<IReadOnlyList<PostSitemapPart>> PartsAsync(PostsDbContext db, CancellationToken ct)
    {
        var months = await Listed(db)
            .GroupBy(p => new { p.PublishedAt!.Value.UtcDateTime.Year, p.PublishedAt!.Value.UtcDateTime.Month })
            .Select(g => new
            {
                g.Key.Year,
                g.Key.Month,
                Count = g.Count(),
                ModifiedAt = g.Max(p => p.EditedAt ?? p.PublishedAt!.Value),
            })
            .OrderBy(m => m.Year).ThenBy(m => m.Month)
            .ToListAsync(ct);
        return
        [
            .. months.SelectMany(m => Enumerable.Range(1, (m.Count + PartSize - 1) / PartSize).Select(number =>
                new PostSitemapPart(
                    new DateOnly(m.Year, m.Month, 1).ToString(_monthFormat, CultureInfo.InvariantCulture),
                    number,
                    m.ModifiedAt))),
        ];
    }

    private static async Task<IResult> PartAsync(
        string month,
        int number,
        PostsDbContext db,
        IBlogDirectory blogs,
        IEnumerable<IFeedExclusionSource> exclusionSources,
        CancellationToken ct)
    {
        if (!DateTimeOffset.TryParseExact(
                month, _monthFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var from)
            || from.Year is < 2000 or > 9000
            || number is < 1 or > int.MaxValue / PartSize)
        {
            return ApiProblems.NotFound(PartNotFoundCode);
        }

        var to = from.AddMonths(1);
        var rows = await Listed(db)
            .Where(p => p.PublishedAt >= from && p.PublishedAt < to)
            .OrderBy(p => p.PublishedAt).ThenBy(p => p.Id)
            .Skip((number - 1) * PartSize)
            .Take(PartSize)
            .Select(p => new
            {
                p.Id,
                p.Title,
                p.BlogId,
                p.AuthorAccountId,
                p.NoIndex,
                ModifiedAt = p.EditedAt ?? p.PublishedAt!.Value,
            })
            .ToListAsync(ct);
        if (rows.Count == 0)
        {
            return ApiProblems.NotFound(PartNotFoundCode);
        }

        // What no guest sees is left out whoever asks: the answer is for search engines. So is what its author closed to
        // them (ADR-0228); it is cut after the page, so the other posts keep their part.
        var excluded = await ReaderExclusions.ForGuestAsync(exclusionSources, ct);
        var hiddenPosts = excluded.Posts.ToHashSet();
        var hiddenBlogs = excluded.Blogs.ToHashSet();
        var hiddenAuthors = excluded.Authors.ToHashSet();
        var shown = rows
            .Where(p => !p.NoIndex && !hiddenPosts.Contains(p.Id) && !hiddenBlogs.Contains(p.BlogId)
                && !hiddenAuthors.Contains(p.AuthorAccountId))
            .ToList();
        var addresses = await blogs.OpenAddressesAsync([.. shown.Select(p => p.BlogId).Distinct()], ct);
        return TypedResults.Ok<IReadOnlyList<SitemapPostView>>(
        [
            .. shown.Where(p => addresses.ContainsKey(p.BlogId))
                .Select(p => new SitemapPostView(p.Id, PostSlug.From(p.Title), addresses[p.BlogId], p.ModifiedAt)),
        ]);
    }

    private static IQueryable<Post> Listed(PostsDbContext db) =>
        db.Posts.AsNoTracking()
            .Where(p => p.Status == PostStatus.Published && p.PublishedAt != null && p.RepostOfPostId == null);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The cache of the sitemap failed; reading the database.")]
    private static partial void LogCacheFailed(ILogger logger, Exception exception);

    private sealed record Stored(DateTimeOffset ExpiresAt, IReadOnlyList<PostSitemapPart> Parts);
}
