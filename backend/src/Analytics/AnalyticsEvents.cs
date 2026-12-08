using System.Text.Json;
using Microsoft.Extensions.Logging;
using Platform.Caching;

namespace Platform.Analytics;

/// <summary>
/// Where a module puts its events for the analytics database (ADR-0234): one step in Redis. The workers deliver them
/// later, so a module never waits for that database.
/// </summary>
public interface IAnalyticsEvents
{
    /// <summary><c>false</c> while <c>Analytics:Provider</c> is off: a module then need not collect events at all.</summary>
    bool Enabled { get; }

    /// <summary>
    /// Appends <paramref name="rows"/> to the stream in one step, unless a call with the same <paramref name="once"/>
    /// did it within a day: a caller that repeats its work repeats this call too. A row is serialized to the columns of
    /// the table, <c>PostId</c> as <c>post_id</c>. When <c>Analytics:MaxPending</c> events already wait, the rows that
    /// do not fit are dropped, counted and logged. Give a few thousand rows at most: the step holds Redis.
    /// </summary>
    Task AppendAsync<TRow>(
        AnalyticsStreamDefinition stream, string once, IReadOnlyCollection<TRow> rows, CancellationToken cancellationToken);
}

internal sealed partial class BufferedAnalyticsEvents(
    IWriteBuffer buffer, AnalyticsMetrics metrics, int maxPending, ILogger<BufferedAnalyticsEvents> log) : IAnalyticsEvents
{
    private static readonly TimeSpan _onceLifetime = TimeSpan.FromDays(1);

    private static readonly JsonSerializerOptions _json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    public bool Enabled => true;

    public async Task AppendAsync<TRow>(
        AnalyticsStreamDefinition stream, string once, IReadOnlyCollection<TRow> rows, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count == 0)
        {
            return;
        }

        var lines = rows.Select(row => JsonSerializer.Serialize(row, _json)).ToList();
        var dropped = await buffer.AppendManyOnceAsync(
            stream.Buffer, once, _onceLifetime, lines, maxPending, cancellationToken);
        if (dropped > 0)
        {
            metrics.Dropped(stream, dropped, "buffer_full");
            LogDropped(log, dropped, stream.Name, maxPending);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Dropped {Count} events of the analytics stream {Stream}: {Max} already wait for delivery")]
    private static partial void LogDropped(ILogger logger, int count, string stream, int max);
}

/// <summary><see cref="IAnalyticsEvents"/> of a host whose analytics is off: nothing is kept.</summary>
internal sealed class NoAnalyticsEvents : IAnalyticsEvents
{
    public bool Enabled => false;

    public Task AppendAsync<TRow>(
        AnalyticsStreamDefinition stream, string once, IReadOnlyCollection<TRow> rows, CancellationToken cancellationToken) =>
        Task.CompletedTask;
}
