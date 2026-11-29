using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;
using Platform.Http;
using Platform.Http.Problems;
using Platform.Http.RateLimiting;

namespace Platform.Modules.Posts;

/// <summary>A tag the editor's suggestion offers (E05-21, ADR-0148).</summary>
/// <param name="Name">The tag as it is stored: lower-case, without <c>#</c>.</param>
/// <param name="Posts">How many posts published in the last <see cref="TagSuggestionEndpoints.Window"/> carry it.</param>
public sealed record TagSuggestionView(string Name, int Posts);

/// <summary>
/// <c>/api/v1/tags/suggestions</c> (E05-21, ADR-0148): the tags of posts published in the last
/// <see cref="Window"/> that begin with what the author typed after <c>#</c>, the most used first, for the editor's
/// suggestion. The prefix is asked for in any case, with or without its <c>#</c>; one that cannot begin a tag is a
/// validation error. Only a signed-in account asks (the editor is for authors), within <see cref="Policy"/>; the answer
/// for a prefix is kept in the cache for <see cref="Lifetime"/>, so typing does not read the table on every key. The
/// tags come from <c>posts.tags</c> (ADR-0120); the Posts module answers over its own table.
/// </summary>
public sealed partial class TagSuggestionEndpoints : IApiEndpoints
{
    /// <summary>The most tags one answer gives.</summary>
    public const int Limit = 8;

    /// <summary>The rate limit of <c>GET /api/v1/tags/suggestions</c>: per account.</summary>
    public const string Policy = "posts.tag-suggestions";

    /// <summary>Sixty prefixes a minute per account: typing tags with the suggestion's pause asks far fewer.</summary>
    public static RateLimitPolicy PolicyDefaults { get; } = new(60, TimeSpan.FromMinutes(1));

    /// <summary>How long the answer for a prefix is given from the cache: a new tag shows this late at most.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    /// <summary>How far back the published posts are read: the suggestion offers the tags in use now.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromDays(90);

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    public void MapV1(IEndpointRouteBuilder v1)
    {
        v1.MapGroup("/tags").WithTags("Tags")
            .MapGet("/suggestions", GetAsync)
            .RequireAuthorization()
            .WithRateLimit(Policy)
            .Produces<IReadOnlyList<TagSuggestionView>>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .WithName("SuggestTags")
            .WithSummary("The tags of recently published posts that begin with a prefix, the most used first");
    }

    /// <summary>The stored form of a prefix of a tag, or <c>null</c> when no tag begins with it.</summary>
    public static string? Prefix(string? q)
    {
        var word = q?.Trim().TrimStart('#');
        return word is { Length: > 0 and <= Hashtags.MaxLength } && Word().IsMatch(word)
            ? word.ToLowerInvariant()
            : null;
    }

    /// <summary>The cache key of the answer for a prefix in its stored form.</summary>
    public static string Key(string prefix) => "posts:tag-suggestions:" + prefix;

    private static async Task<IResult> GetAsync(
        string? q,
        PostsDbContext db,
        IDistributedCache cache,
        TimeProvider time,
        ILogger<TagSuggestionEndpoints> logger,
        CancellationToken ct)
    {
        if (Prefix(q) is not { } prefix)
        {
            return ApiProblems.Validation(
                new Dictionary<string, string[]>
                {
                    ["q"] = [$"The beginning of a tag: letters, digits and _, at most {Hashtags.MaxLength}."],
                },
                "Not the beginning of a tag.");
        }

        var key = Key(prefix);
        var cached = true;
        try
        {
            if (await cache.GetAsync(key, ct) is { } bytes
                && JsonSerializer.Deserialize<TagSuggestionView[]>(bytes, _json) is { } stored)
            {
                return TypedResults.Ok<IReadOnlyList<TagSuggestionView>>(stored);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogCacheFailed(logger, exception);
            cached = false;
        }

        var since = time.GetUtcNow() - Window;
        var rows = await db.Database
            .SqlQuery<TagRow>(
                $"""
                SELECT tag AS "Name", count(*)::int AS "Posts"
                FROM posts.posts, unnest(tags) AS tag
                WHERE status = 'Published' AND deleted_at IS NULL AND published_at >= {since}
                    AND starts_with(tag, {prefix})
                GROUP BY tag
                ORDER BY count(*) DESC, tag
                LIMIT {Limit}
                """)
            .ToListAsync(ct);
        TagSuggestionView[] tags = [.. rows.Select(r => new TagSuggestionView(r.Name, r.Posts))];
        if (cached)
        {
            try
            {
                await cache.SetAsync(
                    key,
                    JsonSerializer.SerializeToUtf8Bytes(tags, _json),
                    new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = Lifetime },
                    ct);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogCacheFailed(logger, exception);
            }
        }

        return TypedResults.Ok<IReadOnlyList<TagSuggestionView>>(tags);
    }

    [GeneratedRegex(@"^[\p{L}\p{M}\p{N}_]+$")]
    private static partial Regex Word();

    [LoggerMessage(Level = LogLevel.Warning, Message = "The cache of tag suggestions failed; reading the posts.")]
    private static partial void LogCacheFailed(ILogger logger, Exception exception);

    private sealed class TagRow
    {
        public string Name { get; init; } = string.Empty;

        public int Posts { get; init; }
    }
}
