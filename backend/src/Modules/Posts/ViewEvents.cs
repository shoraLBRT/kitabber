using Platform.Analytics;

namespace Platform.Modules.Posts;

/// <summary>
/// The events of views in the analytics database (E16-18, FR-STATS, ADR-0234): a row for every impression of a card,
/// every opening of a post and every read-through (E16-19, ADR-0251) that was counted (ADR-0071), so a viewer gives a
/// post at most one of each a day. The row says nothing about the viewer: no account, no pseudonym, no address, and the
/// time only to the hour, so it cannot be matched with the row of <c>posts.post_views</c> by its moment.
/// </summary>
public static class ViewEvents
{
    public const string Impression = "impression";
    public const string Open = "open";
    public const string Read = "read";

    /// <summary>
    /// The table <c>view_events</c>, described in docs/ANALYTICS.md. A change is a new repeatable statement at the end.
    /// </summary>
    public static AnalyticsStreamDefinition Stream { get; } = new(
        "views",
        "view_events",
        [
            """
            CREATE TABLE IF NOT EXISTS view_events
            (
                event_id UUID COMMENT 'random id of the event; leads to nobody',
                kind Enum8('impression' = 1, 'open' = 2) COMMENT 'a card seen in a feed, or the page of the post opened',
                post_id UUID COMMENT 'the post (posts.posts.id)',
                blog_id UUID COMMENT 'the blog the post was in when the view was counted',
                hour DateTime('UTC') COMMENT 'the hour of the view, UTC'
            )
            ENGINE = ReplacingMergeTree
            PARTITION BY toYYYYMM(hour)
            ORDER BY (blog_id, post_id, kind, hour, event_id)
            TTL hour + INTERVAL 24 MONTH
            SETTINGS non_replicated_deduplication_window = 10000
            """,
            // E16-19: read-throughs, and where the reader of an opening came from. Adding a value to an Enum8 changes
            // only the metadata, and repeating the statement changes nothing.
            """
            ALTER TABLE view_events
                MODIFY COLUMN kind Enum8('impression' = 1, 'open' = 2, 'read' = 3)
                COMMENT 'a card seen in a feed, the page of the post opened, or its text read to the end'
            """,
            """
            ALTER TABLE view_events
                ADD COLUMN IF NOT EXISTS source LowCardinality(String) DEFAULT ''
                COMMENT 'for an opening: the kind of page the reader came from; empty when unknown'
            """,
        ]);

    /// <summary>The value of <c>kind</c> for a counted view of <paramref name="kind"/>.</summary>
    public static string KindOf(ViewKind kind) => kind switch
    {
        ViewKind.Open => Open,
        ViewKind.ReadThrough => Read,
        _ => Impression,
    };
}

/// <summary>A row of <c>view_events</c>.</summary>
/// <param name="EventId">Random, not version 7: the time inside a version 7 id is finer than <paramref name="Hour"/>.</param>
public sealed record ViewEventRow(Guid EventId, string Kind, Guid PostId, Guid BlogId, DateTime Hour)
{
    /// <summary>For an opening, where the reader came from (<see cref="ViewRules.Sources"/>); empty otherwise.</summary>
    public string Source { get; init; } = string.Empty;

    public static ViewEventRow Create(string kind, Guid postId, Guid blogId, DateTimeOffset at)
    {
        var utc = at.UtcDateTime;
        return new ViewEventRow(Guid.NewGuid(), kind, postId, blogId, utc.Date.AddHours(utc.Hour));
    }
}
