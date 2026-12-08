using System.Collections.Concurrent;
using Platform.Realtime;

namespace Platform.Testing.Realtime;

/// <summary>
/// Keeps every event a module publishes to the realtime channel instead of sending it: a test host puts it in place of
/// <see cref="IRealtimePublisher"/> to see what readers would receive, without a hub or a client.
/// </summary>
public sealed class RecordingPublisher : IRealtimePublisher
{
    private readonly ConcurrentQueue<(RealtimeTopic Topic, string Type, object? Data)> _events = new();
    private TaskCompletionSource _added = NewSignal();

    public IReadOnlyList<(RealtimeTopic Topic, string Type, object? Data)> Published => [.. _events];

    public void Clear() => _events.Clear();

    public Task PublishAsync(RealtimeTopic topic, string type, object? data, CancellationToken cancellationToken = default)
    {
        _events.Enqueue((topic, type, data));
        Interlocked.Exchange(ref _added, NewSignal()).SetResult();
        return Task.CompletedTask;
    }

    /// <summary>
    /// Waits until an event that matches <paramref name="match"/> is published, or returns at once if one already was.
    /// A module publishes after it saves, so a test that looks at the events waits for the event, not for the record.
    /// </summary>
    /// <exception cref="TimeoutException">No such event came within <paramref name="timeout"/>.</exception>
    public async Task WaitForAsync(
        Func<(RealtimeTopic Topic, string Type, object? Data), bool> match, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        while (true)
        {
            // Taken before the look at the events: one published in between completes this signal.
            var added = Volatile.Read(ref _added).Task;
            if (_events.Any(match))
            {
                return;
            }

            try
            {
                await added.WaitAsync(limit.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException(
                    $"The expected event was not published in {timeout.TotalSeconds:0}s; published: {string.Join(", ", _events)}");
            }
        }
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
