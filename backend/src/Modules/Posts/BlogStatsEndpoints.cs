using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Platform.Analytics;
using Platform.Http;
using Platform.Http.Problems;
using Platform.Modules.Blogs.Contracts;

namespace Platform.Modules.Posts;

/// <summary>One day of a blog's statistics, a day by Moscow time.</summary>
/// <param name="NewSubscribers">The current subscribers who subscribed that day.</param>
public sealed record BlogStatsDay(DateOnly Day, long Impressions, long Opens, long ReadThroughs, int NewSubscribers);

/// <summary>One of the posts of the blog opened most in the period.</summary>
public sealed record BlogStatsPost(
    Guid PostId,
    string? Title,
    DateTimeOffset? PublishedAt,
    long Impressions,
    long Opens,
    long ReadThroughs);

/// <summary>
/// The statistics of the owner's blog or topic for a period (E16-20, FR-STATS, ADR-0252).
/// </summary>
/// <param name="Kind"><c>personal</c> or <c>topic</c>.</param>
/// <param name="From">The first day of the period, Moscow time.</param>
/// <param name="To">The last day of the period, included.</param>
/// <param name="Available">
/// <c>false</c> when the analytics database is not read here or did not answer: the views of the period are zeros and
/// there are no top posts; the subscribers are still there.
/// </param>
/// <param name="Subscribers">How many follow the blog now.</param>
/// <param name="NewSubscribers">The current subscribers who subscribed within the period.</param>
/// <param name="Days">Every day of the period, the days without views included.</param>
/// <param name="TopPosts">The posts opened most in the period, at most ten, the most opened first.</param>
public sealed record BlogStatsView(
    Guid BlogId,
    string Kind,
    DateOnly From,
    DateOnly To,
    bool Available,
    long Impressions,
    long Opens,
    long ReadThroughs,
    int Subscribers,
    int NewSubscribers,
    IReadOnlyList<BlogStatsDay> Days,
    IReadOnlyList<BlogStatsPost> TopPosts);

/// <summary>
/// The statistics of a blog (E16-20, FR-STATS, ADR-0252): the views of the posts in the blog by day, read from the
/// analytics database by the blog the post was in when it was viewed, the subscribers from the Blogs module, and the
/// posts opened most. Only the owner of the personal blog or of the topic sees them. The period and the days are those
/// of a post's statistics (ADR-0251); nothing is cached here.
/// </summary>
public sealed partial class BlogStatsEndpoints : IApiEndpoints
{
    /// <summary>How many of the posts opened most the statistics list.</summary>
    public const int TopPostCount = 10;

    public const string NotOwnerCode = "posts.not_blog_owner";

    // More rows than are shown: a deleted post of the list is skipped, and the next one takes its place.
    private const int _topRows = 50;

    private const string _daysQuery =
        """
        SELECT toString(toDate(hour, 'Europe/Moscow')) AS day, toString(kind) AS kind, toUInt64(count()) AS n
        FROM view_events FINAL
        WHERE blog_id = {blog:UUID} AND hour >= {from:DateTime('UTC')} AND hour < {until:DateTime('UTC')}
        GROUP BY day, kind
        """;

    private const string _topQuery =
        """
        SELECT toString(post_id) AS post,
            toUInt64(countIf(kind = 'open')) AS opens,
            toUInt64(countIf(kind = 'impression')) AS impressions,
            toUInt64(countIf(kind = 'read')) AS reads
        FROM view_events FINAL
        WHERE blog_id = {blog:UUID} AND hour >= {from:DateTime('UTC')} AND hour < {until:DateTime('UTC')}
        GROUP BY post_id
        HAVING opens > 0
        ORDER BY opens DESC, impressions DESC, post
        LIMIT {limit:UInt32}
        """;

    public void MapV1(IEndpointRouteBuilder v1)
    {
        v1.MapGroup("/blogs").WithTags("Blogs").RequireAuthorization()
            .MapGet("/{id:guid}/stats", GetAsync)
            .Produces<BlogStatsView>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetBlogStats")
            .WithSummary("The statistics of the owner's blog or topic for a period: openings by day, subscribers, top posts");
    }

    /// <param name="from">The first day, <c>yyyy-MM-dd</c>; with <paramref name="to"/>, at most 366 days.</param>
    /// <param name="to">The last day, included; today by Moscow time when missing.</param>
    private static async Task<IResult> GetAsync(
        Guid id,
        string? from,
        string? to,
        ClaimsPrincipal user,
        PostsDbContext db,
        IBlogDirectory blogs,
        IBlogSubscriptions subscriptions,
        IAnalyticsReader analytics,
        TimeProvider time,
        ILogger<BlogStatsEndpoints> log,
        CancellationToken ct)
    {
        if (PostEndpoints.AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        if (await blogs.FindAsync(id, ct) is not { } blog)
        {
            return ApiProblems.NotFound(BlogFeedEndpoints.BlogNotFoundCode);
        }

        if (blog.OwnerAccountId != account)
        {
            return ApiProblems.Forbidden(NotOwnerCode, "Only the owner sees the statistics of a blog.");
        }

        if (PostStatsEndpoints.Period(from, to, PostStatsEndpoints.Today(time)) is not ({ } first, { } last))
        {
            return ApiProblems.Validation(new Dictionary<string, string[]>
            {
                ["from"] =
                [
                    $"Период — даты в виде ГГГГ-ММ-ДД, начало не позже конца, не больше {PostStatsEndpoints.MaxDays} дней.",
                ],
            });
        }

        var days = new Dictionary<DateOnly, long[]>();
        for (var day = first; day <= last; day = day.AddDays(1))
        {
            days[day] = new long[4];
        }

        var growth = await subscriptions.SubscriberGrowthAsync(
            id,
            PostStatsEndpoints.StartOf(first).ToUniversalTime(),
            PostStatsEndpoints.StartOf(last.AddDays(1)).ToUniversalTime(),
            ct);
        foreach (var joined in growth.Joined)
        {
            if (days.TryGetValue(PostStatsEndpoints.DayOf(joined), out var counts))
            {
                counts[3]++;
            }
        }

        var top = new List<(Guid Post, long Opens, long Impressions, long Reads)>();
        var available = analytics.Enabled;
        if (available)
        {
            var parameters = new Dictionary<string, string>
            {
                ["blog"] = id.ToString("D"),
                ["from"] = PostStatsEndpoints.Moment(first),
                ["until"] = PostStatsEndpoints.Moment(last.AddDays(1)),
                ["limit"] = _topRows.ToString(CultureInfo.InvariantCulture),
            };
            try
            {
                foreach (var row in await analytics.QueryAsync(_daysQuery, parameters, ct))
                {
                    AddDay(row, days);
                }

                foreach (var row in await analytics.QueryAsync(_topQuery, parameters, ct))
                {
                    if (TopRow(row) is { } item)
                    {
                        top.Add(item);
                    }
                }
            }
            catch (AnalyticsUnavailableException error)
            {
                LogUnavailable(log, error);
                available = false;
                top.Clear();
                foreach (var counts in days.Values)
                {
                    Array.Clear(counts, 0, 3);
                }
            }
        }

        var list = days.Select(d => new BlogStatsDay(d.Key, d.Value[0], d.Value[1], d.Value[2], (int)d.Value[3])).ToList();
        return TypedResults.Ok(new BlogStatsView(
            id,
            blog.Kind == BlogKind.Personal ? "personal" : "topic",
            first,
            last,
            available,
            list.Sum(d => d.Impressions),
            list.Sum(d => d.Opens),
            list.Sum(d => d.ReadThroughs),
            growth.Total,
            list.Sum(d => d.NewSubscribers),
            list,
            await TopPostsAsync(top, account, db, ct)));
    }

    // The posts of the rows that still exist and that the owner may see, in the order of the rows, at most ten.
    private static async Task<IReadOnlyList<BlogStatsPost>> TopPostsAsync(
        List<(Guid Post, long Opens, long Impressions, long Reads)> rows, Guid account, PostsDbContext db, CancellationToken ct)
    {
        if (rows.Count == 0)
        {
            return [];
        }

        var ids = rows.Select(r => r.Post).ToList();
        var posts = (await db.Posts.AsNoTracking().Where(p => ids.Contains(p.Id)).ToListAsync(ct))
            .Where(p => PostRules.MaySee(p, account))
            .ToDictionary(p => p.Id);
        return
        [
            .. rows.Where(r => posts.ContainsKey(r.Post)).Take(TopPostCount).Select(r => new BlogStatsPost(
                r.Post, posts[r.Post].Title, posts[r.Post].PublishedAt, r.Impressions, r.Opens, r.Reads)),
        ];
    }

    private static (Guid Post, long Opens, long Impressions, long Reads)? TopRow(JsonElement row) =>
        Guid.TryParse(row.GetProperty("post").GetString(), out var post)
            ? (post, row.GetProperty("opens").GetInt64(), row.GetProperty("impressions").GetInt64(),
                row.GetProperty("reads").GetInt64())
            : null;

    private static void AddDay(JsonElement row, Dictionary<DateOnly, long[]> days)
    {
        if (!DateOnly.TryParseExact(
                row.GetProperty("day").GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None,
                out var day)
            || !days.TryGetValue(day, out var counts))
        {
            return;
        }

        var n = row.GetProperty("n").GetInt64();
        switch (row.GetProperty("kind").GetString())
        {
            case ViewEvents.Impression:
                counts[0] += n;
                break;
            case ViewEvents.Open:
                counts[1] += n;
                break;
            case ViewEvents.Read:
                counts[2] += n;
                break;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The statistics of a blog are unavailable: the analytics database did not answer")]
    private static partial void LogUnavailable(ILogger logger, Exception error);
}
