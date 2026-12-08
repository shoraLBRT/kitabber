using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Platform.Caching;

namespace Platform.Analytics;

/// <summary>
/// Delivers the buffered events to the analytics database in batches (ADR-0234). A batch leaves the buffer only after
/// the database took it; a failed one stays and is claimed again when its lease runs out, with the same rows in the same
/// parts and so with the same tokens, which keeps a repeat from doubling the rows.
/// </summary>
internal sealed partial class AnalyticsDelivery(
    IWriteBuffer buffer,
    IAnalyticsSink sink,
    IEnumerable<AnalyticsStreamDefinition> streams,
    AnalyticsMetrics metrics,
    ILogger<AnalyticsDelivery> log)
{
    /// <summary>Rows per insert. Not a setting: a batch must be cut the same way on every attempt.</summary>
    public const int InsertSize = 10_000;

    /// <summary>How long a claimed batch stays with its instance before it is sent again.</summary>
    public static readonly TimeSpan Lease = TimeSpan.FromMinutes(1);

    // A pass stops after this many batches of a stream, so a busy one never holds the others; the next pass goes on.
    private const int _maxBatches = 20;

    /// <summary>Delivers what waits in every stream; <c>false</c> when a stream failed and a longer pause is due.</summary>
    public async Task<bool> DeliverAsync(CancellationToken ct)
    {
        var succeeded = true;
        foreach (var stream in streams)
        {
            try
            {
                for (var i = 0; i < _maxBatches && await buffer.ClaimAsync(stream.Buffer, Lease, ct) is { } batch; i++)
                {
                    await DeliverAsync(stream, batch, ct);
                    await buffer.CompleteAsync(batch, ct);
                }
            }
            catch (Exception error) when (!ct.IsCancellationRequested)
            {
                succeeded = false;
                metrics.Failed(stream);
                LogFailed(log, error, stream.Name);
            }
        }

        return succeeded;
    }

    private async Task DeliverAsync(AnalyticsStreamDefinition stream, WriteBatch batch, CancellationToken ct)
    {
        var part = 0;
        foreach (var rows in batch.Entries.Chunk(InsertSize))
        {
            try
            {
                await sink.InsertAsync(stream, $"{batch.Id}:{part++}", rows, ct);
                metrics.Delivered(stream, rows.Length);
            }
            catch (AnalyticsRejectedException error)
            {
                // Sent again it would be refused again, and hold every later event behind it.
                metrics.Dropped(stream, rows.Length, "rejected");
                LogRejected(log, error, rows.Length, stream.Name);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Delivering the analytics stream {Stream} failed; the events wait and will be sent again")]
    private static partial void LogFailed(ILogger logger, Exception error, string stream);

    [LoggerMessage(Level = LogLevel.Error,
        Message = "The analytics database refused {Count} events of the stream {Stream} as malformed; they are dropped")]
    private static partial void LogRejected(ILogger logger, Exception error, int count, string stream);
}

/// <summary>
/// Runs <see cref="AnalyticsDelivery"/> every <c>Analytics:DeliverySeconds</c>; after a failure it waits twice as long
/// each time, up to <see cref="MaxPause"/>. Nothing is sent on stop: the events are in Redis, not in the process.
/// </summary>
internal sealed class AnalyticsDeliveryService(AnalyticsDelivery delivery, TimeProvider time, TimeSpan interval)
    : BackgroundService
{
    public static readonly TimeSpan MaxPause = TimeSpan.FromMinutes(5);

    /// <summary>The pause after a pass: the interval, or twice the last pause when the pass failed.</summary>
    public static TimeSpan NextPause(TimeSpan interval, TimeSpan last, bool succeeded)
    {
        if (succeeded || interval >= MaxPause)
        {
            return interval;
        }

        var doubled = last * 2;
        return doubled < MaxPause ? doubled : MaxPause;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var pause = interval;
        try
        {
            while (true)
            {
                await Task.Delay(pause, time, stoppingToken);
                pause = NextPause(interval, pause, await delivery.DeliverAsync(stoppingToken));
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping: a batch that was being sent is claimed again after its lease.
        }
    }
}
