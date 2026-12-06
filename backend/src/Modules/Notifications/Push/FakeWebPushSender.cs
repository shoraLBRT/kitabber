using System.Collections.Concurrent;

namespace Platform.Modules.Notifications.Push;

/// <summary>
/// The push of tests and a developer's machine (<c>Notifications:WebPush:Provider=Fake</c>, ADR-0200): it never touches
/// the network and records what it would send. An endpoint in <see cref="Gone"/> answers like a subscription the push
/// service dropped, one in <see cref="Failing"/> like a service that is down.
/// </summary>
public sealed class FakeWebPushSender : IWebPushSender
{
    private readonly ConcurrentQueue<(WebPushTarget Target, string Payload)> _sent = new();

    /// <summary>The endpoints answered with <see cref="WebPushOutcome.Gone"/>.</summary>
    public ConcurrentDictionary<string, bool> Gone { get; } = new(StringComparer.Ordinal);

    /// <summary>The endpoints answered with <see cref="WebPushOutcome.Failed"/>.</summary>
    public ConcurrentDictionary<string, bool> Failing { get; } = new(StringComparer.Ordinal);

    /// <summary>The pushes delivered, in order.</summary>
    public IReadOnlyList<(WebPushTarget Target, string Payload)> Sent => [.. _sent];

    public Task<WebPushOutcome> SendAsync(WebPushTarget target, string payload, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (Gone.ContainsKey(target.Endpoint))
        {
            return Task.FromResult(WebPushOutcome.Gone);
        }

        if (Failing.ContainsKey(target.Endpoint))
        {
            return Task.FromResult(WebPushOutcome.Failed);
        }

        _sent.Enqueue((target, payload));
        return Task.FromResult(WebPushOutcome.Delivered);
    }

    public void Clear()
    {
        _sent.Clear();
        Gone.Clear();
        Failing.Clear();
    }
}
