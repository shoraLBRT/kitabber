using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Platform.Realtime;
using Platform.Testing.Api;

namespace Platform.Testing.Realtime;

/// <summary>A signed-in client of the realtime hub of an in-process API (the host needs the test authentication).</summary>
public sealed class HubClient : IAsyncDisposable
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private readonly HubConnection _connection;
    private readonly Channel<RealtimeEvent> _events = Channel.CreateUnbounded<RealtimeEvent>();

    private HubClient(HubConnection connection)
    {
        _connection = connection;
        connection.On<RealtimeEvent>(nameof(IRealtimeClient.Receive), e => _events.Writer.TryWrite(e));
    }

    /// <summary>Whether an event is waiting that nobody has read.</summary>
    public bool HasMore => _events.Reader.TryPeek(out _);

    /// <summary>Connects as <paramref name="account"/>; the hub has run its <c>OnConnectedAsync</c> when this returns.</summary>
    public static async Task<HubClient> ConnectAsync(PlatformApiFactory api, Guid account, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(api);
        var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(api.Server.BaseAddress, RealtimeServiceCollectionExtensions.HubPath), options =>
            {
                // The in-process server has no sockets: long polling through its handler.
                options.Transports = HttpTransportType.LongPolling;
                options.HttpMessageHandlerFactory = _ => api.Server.CreateHandler();
                options.Headers[TestAuthentication.AccountHeader] = account.ToString("D");
            })
            .Build();
        var client = new HubClient(connection);
        await connection.StartAsync(ct);
        // The hub reads invocations only after OnConnectedAsync, so one round trip means it has finished.
        await client.UnsubscribeAsync(RealtimeTopic.Post(Guid.Empty), ct);
        return client;
    }

    public Task SubscribeAsync(RealtimeTopic topic, CancellationToken ct) =>
        _connection.InvokeAsync("Subscribe", topic.Name, ct);

    public Task UnsubscribeAsync(RealtimeTopic topic, CancellationToken ct) =>
        _connection.InvokeAsync("Unsubscribe", topic.Name, ct);

    public async Task<RealtimeEvent> NextAsync(CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_wait);
        return await _events.Reader.ReadAsync(timeout.Token);
    }

    /// <summary>The next event, which must be the status of <paramref name="account"/>: whether it is online.</summary>
    public async Task<bool> NextPresenceAsync(Guid account, CancellationToken ct)
    {
        var next = await NextAsync(ct);
        return (next.Topic, next.Type) == (RealtimeTopic.Presence(account).Name, PresenceMonitor.ChangedEvent)
            ? ((JsonElement)next.Data!).GetProperty("online").GetBoolean()
            : throw new InvalidOperationException($"Not the status of {account}: {next}");
    }

    public ValueTask DisposeAsync() => _connection.DisposeAsync();
}
