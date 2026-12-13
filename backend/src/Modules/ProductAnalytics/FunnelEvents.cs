using Platform.Analytics;

namespace Platform.Modules.ProductAnalytics;

/// <summary>
/// The steps of funnels in the analytics database (E17-09, ADR-0268): a row for every step an attempt reached, at most
/// one a day for the same attempt and step. The row says nothing about the person: no account, no address, no browser,
/// only the random id of the attempt, and the time only to the UTC day.
/// </summary>
public static class FunnelEvents
{
    /// <summary>
    /// The table <c>funnel_events</c>, described in docs/ANALYTICS.md. A change is a new repeatable statement at the end.
    /// </summary>
    public static AnalyticsStreamDefinition Stream { get; } = new(
        "funnels",
        "funnel_events",
        [
            """
            CREATE TABLE IF NOT EXISTS funnel_events
            (
                event_id UUID COMMENT 'random id of the event; leads to nobody',
                funnel LowCardinality(String) COMMENT 'the funnel: signup or publishing',
                step LowCardinality(String) COMMENT 'the step of the funnel the attempt reached',
                attempt UUID COMMENT 'random id the browser made for one attempt at the funnel; leads to nobody',
                day Date COMMENT 'the UTC day of the step'
            )
            ENGINE = ReplacingMergeTree
            PARTITION BY toYYYYMM(day)
            ORDER BY (funnel, day, attempt, step, event_id)
            TTL day + INTERVAL 24 MONTH
            SETTINGS non_replicated_deduplication_window = 10000
            """,
        ]);
}

/// <summary>A row of <c>funnel_events</c>.</summary>
public sealed record FunnelEventRow(Guid EventId, string Funnel, string Step, Guid Attempt, DateOnly Day)
{
    public static FunnelEventRow Create(string funnel, string step, Guid attempt, DateTimeOffset at) =>
        new(Guid.NewGuid(), funnel, step, attempt, DateOnly.FromDateTime(at.UtcDateTime));
}
