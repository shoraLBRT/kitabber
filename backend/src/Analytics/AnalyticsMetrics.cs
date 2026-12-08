using System.Diagnostics.Metrics;

namespace Platform.Analytics;

/// <summary>
/// What happened to the events, by stream, on the meter <c>Platform.Analytics</c> (ADR-0015): a lost event shows here
/// and in the log, never on the site.
/// </summary>
internal sealed class AnalyticsMetrics
{
    public const string MeterName = "Platform.Analytics";
    public const string DeliveredName = "analytics.events.delivered";
    public const string DroppedName = "analytics.events.dropped";
    public const string FailuresName = "analytics.delivery.failures";

    private readonly Counter<long> _delivered;
    private readonly Counter<long> _dropped;
    private readonly Counter<long> _failures;

    public AnalyticsMetrics(IMeterFactory meters)
    {
        var meter = meters.Create(MeterName);
        _delivered = meter.CreateCounter<long>(DeliveredName, "{event}", "Events the analytics database took");
        _dropped = meter.CreateCounter<long>(
            DroppedName, "{event}", "Events lost: the buffer was full or the database refused the rows");
        _failures = meter.CreateCounter<long>(
            FailuresName, "{delivery}", "Deliveries that failed and will be repeated");
    }

    public void Delivered(AnalyticsStreamDefinition stream, int events) => _delivered.Add(events, Tag(stream));

    public void Dropped(AnalyticsStreamDefinition stream, int events, string reason) =>
        _dropped.Add(events, Tag(stream), new KeyValuePair<string, object?>("reason", reason));

    public void Failed(AnalyticsStreamDefinition stream) => _failures.Add(1, Tag(stream));

    private static KeyValuePair<string, object?> Tag(AnalyticsStreamDefinition stream) => new("stream", stream.Name);
}
