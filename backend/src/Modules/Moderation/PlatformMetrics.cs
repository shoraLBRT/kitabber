using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Posts.Contracts;

namespace Platform.Modules.Moderation;

/// <summary>One UTC day of <see cref="PlatformMetricsView"/>.</summary>
/// <param name="Date">The day.</param>
/// <param name="Registrations">The accounts made that day.</param>
/// <param name="Posts">The posts first published that day (reposts are not counted).</param>
/// <param name="Queued">The items that went to the review queue that day.</param>
/// <param name="Decided">The items of the review queue decided that day.</param>
public sealed record MetricsDayView(DateOnly Date, int Registrations, int Posts, int Queued, int Decided);

/// <summary>The platform's metrics over a period of whole UTC days (E15-14, ADR-0199).</summary>
/// <param name="From">The first day of the period.</param>
/// <param name="To">The last day of the period, inclusive.</param>
/// <param name="Registrations">The accounts made in the period.</param>
/// <param name="Posts">The posts first published in the period.</param>
/// <param name="Queued">The items that went to the review queue in the period: the moderation's load.</param>
/// <param name="Decided">The items of the review queue decided in the period.</param>
/// <param name="AverageDecisionSeconds">
/// The moderation's reaction time: the average time from queueing to the decision of the items decided in the period,
/// in whole seconds; <c>null</c> when none was decided.
/// </param>
/// <param name="MedianDecisionSeconds">The median of the same times; <c>null</c> when none was decided.</param>
/// <param name="Days">Every day of the period, oldest first, the days without events included.</param>
public sealed record PlatformMetricsView(
    DateOnly From,
    DateOnly To,
    int Registrations,
    int Posts,
    int Queued,
    int Decided,
    long? AverageDecisionSeconds,
    long? MedianDecisionSeconds,
    IReadOnlyList<MetricsDayView> Days);

/// <summary>
/// The platform's metrics for the admin panel (E15-14, ADR-0199): registrations from Identity
/// (<see cref="IRegistrationStats"/>), publications from Posts (<see cref="IPublicationStats"/>) and the review queue of
/// this module. Until the analytics database collects these events (ADR-0199) the modules count them over their own
/// tables, each through its contract.
/// </summary>
public sealed class PlatformMetrics(
    ModerationDbContext db, IRegistrationStats registrations, IPublicationStats publications, TimeProvider time)
{
    /// <summary>The longest period, in days.</summary>
    public const int MaxDays = 366;

    /// <summary>The period when none is given: the last 30 days, today included.</summary>
    public const int DefaultDays = 30;

    /// <summary>
    /// The period from the query: the last <see cref="DefaultDays"/> days up to <paramref name="today"/> when no bound is
    /// given, <see cref="DefaultDays"/> days back from <paramref name="to"/> without <paramref name="from"/>, up to
    /// <paramref name="today"/> without <paramref name="to"/>. The error, by the name of the query parameter, when the
    /// period is reversed or longer than <see cref="MaxDays"/> days.
    /// </summary>
    public static (DateOnly From, DateOnly To, IDictionary<string, string[]>? Errors) Period(
        DateOnly? from, DateOnly? to, DateOnly today)
    {
        var last = to ?? today;
        var first = from ?? last.AddDays(1 - DefaultDays);
        if (first > last)
        {
            return (first, last, Error("from", "Начало периода позже его конца."));
        }

        if (last.DayNumber - first.DayNumber + 1 > MaxDays)
        {
            return (first, last, Error("to", string.Create(CultureInfo.InvariantCulture, $"Период — не длиннее {MaxDays} дней.")));
        }

        return (first, last, null);
    }

    /// <summary>The median of <paramref name="seconds"/>, rounded to whole seconds; <c>null</c> for none.</summary>
    public static long? Median(IReadOnlyCollection<double> seconds)
    {
        ArgumentNullException.ThrowIfNull(seconds);
        if (seconds.Count == 0)
        {
            return null;
        }

        var sorted = seconds.Order().ToList();
        var middle = sorted.Count / 2;
        var median = sorted.Count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
        return (long)Math.Round(median, MidpointRounding.AwayFromZero);
    }

    /// <summary>The metrics of the days <paramref name="from"/> to <paramref name="to"/>, both inclusive.</summary>
    public async Task<PlatformMetricsView> ReadAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        var start = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var end = new DateTimeOffset(to.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var accounts = await registrations.ByDayAsync(start, end, ct);
        var posts = await publications.ByDayAsync(start, end, ct);
        var items = await db.ReviewItems.AsNoTracking()
            .Where(i => (i.CreatedAt >= start && i.CreatedAt < end) || (i.DecidedAt >= start && i.DecidedAt < end))
            .Select(i => new { i.CreatedAt, i.DecidedAt })
            .ToListAsync(ct);
        var queued = items.Where(i => i.CreatedAt >= start && i.CreatedAt < end).ToList();
        var decided = items
            .Where(i => i.DecidedAt >= start && i.DecidedAt < end)
            .Select(i => new { i.CreatedAt, DecidedAt = i.DecidedAt!.Value })
            .ToList();
        var queuedByDay = queued.CountBy(i => DayOf(i.CreatedAt)).ToDictionary();
        var decidedByDay = decided.CountBy(i => DayOf(i.DecidedAt)).ToDictionary();
        var durations = decided.Select(i => i.DecidedAt - i.CreatedAt).ToList();
        var days = Enumerable.Range(0, to.DayNumber - from.DayNumber + 1)
            .Select(from.AddDays)
            .Select(day => new MetricsDayView(
                day,
                accounts.GetValueOrDefault(day),
                posts.GetValueOrDefault(day),
                queuedByDay.GetValueOrDefault(day),
                decidedByDay.GetValueOrDefault(day)))
            .ToList();
        return new PlatformMetricsView(
            from,
            to,
            days.Sum(d => d.Registrations),
            days.Sum(d => d.Posts),
            queued.Count,
            decided.Count,
            ReviewStats.Average(durations),
            Median([.. durations.Select(d => Math.Max(0, d.TotalSeconds))]),
            days);
    }

    /// <summary>Today, the UTC day of the clock.</summary>
    public DateOnly Today() => DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);

    private static DateOnly DayOf(DateTimeOffset at) => DateOnly.FromDateTime(at.UtcDateTime);

    private static Dictionary<string, string[]> Error(string field, string message) =>
        new(StringComparer.Ordinal) { [field] = [message] };
}
