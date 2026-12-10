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

namespace Platform.Modules.Posts;

/// <summary>One day of a post's statistics, a day by Moscow time.</summary>
public sealed record PostStatsDay(DateOnly Day, long Impressions, long Opens, long ReadThroughs);

/// <summary>Where the readers who opened a post came from.</summary>
/// <param name="Source">feed, blog, search, post, site, telegram, external, direct — or unknown.</param>
public sealed record PostStatsSource(string Source, long Opens);

/// <summary>
/// The statistics of the author's post for a period (E16-19, FR-STATS, ADR-0251).
/// </summary>
/// <param name="Origin"><c>native</c> or <c>telegram</c>: a post carried over from Telegram is marked.</param>
/// <param name="ViewCount">The exact count of openings since publication, the one the post's card shows.</param>
/// <param name="From">The first day of the period, Moscow time.</param>
/// <param name="To">The last day of the period, included.</param>
/// <param name="Available">
/// <c>false</c> when the analytics database is not read here or did not answer: the numbers of the period are zeros.
/// </param>
/// <param name="ReadThroughs">Readers who saw the end of the text; counted only with the consent "Analytics".</param>
/// <param name="Days">Every day of the period, the days without views included.</param>
/// <param name="Sources">The sources of the openings, the largest first.</param>
public sealed record PostStatsView(
    Guid PostId,
    string? Title,
    string Origin,
    DateTimeOffset? PublishedAt,
    int ViewCount,
    DateOnly From,
    DateOnly To,
    bool Available,
    long Impressions,
    long Opens,
    long ReadThroughs,
    IReadOnlyList<PostStatsDay> Days,
    IReadOnlyList<PostStatsSource> Sources);

/// <summary>
/// The statistics of a post (E16-19, FR-STATS, ADR-0251): impressions in feeds, openings, read-throughs and the sources
/// of the openings by day, read from the analytics database. Only the author and the co-author see them. The numbers
/// follow the views with the delay of one flush and one delivery (seconds; at most the pause of the delivery, which is
/// never longer than an hour); nothing is cached here.
/// </summary>
public sealed partial class PostStatsEndpoints : IApiEndpoints
{
    /// <summary>The longest period, in days: a leap year.</summary>
    public const int MaxDays = 366;

    /// <summary>The period without <c>from</c> and <c>to</c>: the last 30 days, today included.</summary>
    public const int DefaultDays = 30;

    public const string UnknownSource = "unknown";

    // Days are Moscow days, as in the rest of the statistics; Moscow has had no daylight saving time since 2014.
    private static readonly TimeSpan _moscow = TimeSpan.FromHours(3);

    private const string _query =
        """
        SELECT toString(toDate(hour, 'Europe/Moscow')) AS day, toString(kind) AS kind, source, toUInt64(count()) AS n
        FROM view_events FINAL
        WHERE post_id = {post:UUID} AND hour >= {from:DateTime('UTC')} AND hour < {until:DateTime('UTC')}
        GROUP BY day, kind, source
        """;

    public void MapV1(IEndpointRouteBuilder v1)
    {
        v1.MapGroup("/posts").WithTags("Posts").RequireAuthorization()
            .MapGet("/{id:guid}/stats", GetAsync)
            .Produces<PostStatsView>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetPostStats")
            .WithSummary("The statistics of the author's post for a period: impressions, openings, read-throughs, sources");
    }

    /// <param name="from">The first day, <c>yyyy-MM-dd</c>; with <paramref name="to"/>, at most 366 days.</param>
    /// <param name="to">The last day, included; today by Moscow time when missing.</param>
    private static async Task<IResult> GetAsync(
        Guid id,
        string? from,
        string? to,
        ClaimsPrincipal user,
        PostsDbContext db,
        IAnalyticsReader analytics,
        TimeProvider time,
        ILogger<PostStatsEndpoints> log,
        CancellationToken ct)
    {
        if (PostEndpoints.AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        var post = await db.Posts.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, ct);
        if (post is null || !PostRules.MaySee(post, account))
        {
            return ApiProblems.NotFound(PostEndpoints.PostNotFoundCode);
        }

        if (!PostRules.MayChange(post, account))
        {
            return ApiProblems.Forbidden(PostEndpoints.NotAuthorCode, "Only the author sees the statistics of a post.");
        }

        if (Period(from, to, Today(time)) is not ({ } first, { } last))
        {
            return ApiProblems.Validation(new Dictionary<string, string[]>
            {
                ["from"] = [$"Период — даты в виде ГГГГ-ММ-ДД, начало не позже конца, не больше {MaxDays} дней."],
            });
        }

        var days = new Dictionary<DateOnly, long[]>();
        for (var day = first; day <= last; day = day.AddDays(1))
        {
            days[day] = new long[3];
        }

        var sources = new Dictionary<string, long>(StringComparer.Ordinal);
        var available = analytics.Enabled;
        if (available)
        {
            try
            {
                var rows = await analytics.QueryAsync(
                    _query,
                    new Dictionary<string, string>
                    {
                        ["post"] = id.ToString("D"),
                        ["from"] = Moment(first),
                        ["until"] = Moment(last.AddDays(1)),
                    },
                    ct);
                foreach (var row in rows)
                {
                    Add(row, days, sources);
                }
            }
            catch (AnalyticsUnavailableException error)
            {
                LogUnavailable(log, error);
                available = false;
                sources.Clear();
                foreach (var counts in days.Values)
                {
                    Array.Clear(counts);
                }
            }
        }

        var list = days.Select(d => new PostStatsDay(d.Key, d.Value[0], d.Value[1], d.Value[2])).ToList();
        return TypedResults.Ok(new PostStatsView(
            post.Id,
            post.Title,
            post.Origin == PostOrigin.Telegram ? "telegram" : "native",
            post.PublishedAt,
            post.ViewCount,
            first,
            last,
            available,
            list.Sum(d => d.Impressions),
            list.Sum(d => d.Opens),
            list.Sum(d => d.ReadThroughs),
            list,
            [
                .. sources.OrderByDescending(s => s.Value).ThenBy(s => s.Key, StringComparer.Ordinal)
                    .Select(s => new PostStatsSource(s.Key, s.Value)),
            ]));
    }

    /// <summary>The days of the period asked for, or <c>null</c> when it is not a valid one.</summary>
    internal static (DateOnly First, DateOnly Last)? Period(string? from, string? to, DateOnly today)
    {
        if (!TryDay(to, today, out var last) || !TryDay(from, last.AddDays(1 - DefaultDays), out var first))
        {
            return null;
        }

        return first <= last && last.DayNumber - first.DayNumber < MaxDays ? (first, last) : null;
    }

    private static bool TryDay(string? value, DateOnly fallback, out DateOnly day)
    {
        if (string.IsNullOrEmpty(value))
        {
            day = fallback;
            return true;
        }

        return DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day);
    }

    /// <summary>Today by Moscow time, the day the statistics count in.</summary>
    internal static DateOnly Today(TimeProvider time) => DayOf(time.GetUtcNow());

    /// <summary>The start of a Moscow day.</summary>
    internal static DateTimeOffset StartOf(DateOnly day) => new(day.ToDateTime(TimeOnly.MinValue), _moscow);

    /// <summary>The Moscow day of a moment.</summary>
    internal static DateOnly DayOf(DateTimeOffset moment) => DateOnly.FromDateTime(moment.ToOffset(_moscow).DateTime);

    /// <summary>The start of a Moscow day as ClickHouse reads a DateTime('UTC') parameter.</summary>
    internal static string Moment(DateOnly day) =>
        StartOf(day).UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    private static void Add(JsonElement row, Dictionary<DateOnly, long[]> days, Dictionary<string, long> sources)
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
                var source = row.GetProperty("source").GetString() is { Length: > 0 } known ? known : UnknownSource;
                sources[source] = sources.GetValueOrDefault(source) + n;
                break;
            case ViewEvents.Read:
                counts[2] += n;
                break;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The statistics of a post are unavailable: the analytics database did not answer")]
    private static partial void LogUnavailable(ILogger logger, Exception error);
}
