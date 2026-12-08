using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Platform.Realtime;

/// <summary>One person looking at the «онлайн» status of another, or at their own.</summary>
public readonly record struct PresencePair(Guid Viewer, Guid Account);

/// <summary>
/// Who may know that whom is online (E04-09, ADR-0231). The channel asks before every status it sends, so a choice made
/// while a page is open works for that page too. The Blogs module implements it; without a module nobody sees anyone.
/// </summary>
public interface IPresenceRules
{
    /// <summary>Those of <paramref name="pairs"/> whose viewer may see the account's status.</summary>
    Task<IReadOnlySet<PresencePair>> VisibleAsync(
        IReadOnlyCollection<PresencePair> pairs, CancellationToken cancellationToken);
}

internal sealed class NobodySeesPresence : IPresenceRules
{
    public Task<IReadOnlySet<PresencePair>> VisibleAsync(
        IReadOnlyCollection<PresencePair> pairs, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlySet<PresencePair>>(new HashSet<PresencePair>());
}

/// <summary>The data of <see cref="PresenceMonitor.ChangedEvent"/>. There is no «last seen»: only now.</summary>
/// <param name="Online">The account is online and the receiver may know it; <c>false</c> says nothing of the reason.</param>
public sealed record PresenceStatus(bool Online);

/// <summary>
/// The marks «this account has the site open» in the platform cache (Redis, shared by every instance). A mark lives
/// <see cref="Lifetime"/> and nobody removes it: an open connection renews it, and when the last tab closes, or the
/// instance that held it dies, it runs out. So a change of page does not blink and nobody stays online forever.
/// </summary>
internal sealed class PresenceMarks(IDistributedCache cache, TimeProvider time)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(40);

    public Task MarkAsync(Guid account, CancellationToken ct) =>
        cache.SetStringAsync(
            Key(account),
            (time.GetUtcNow() + Lifetime).ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture),
            new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = Lifetime },
            ct);

    // The cache drops the mark on its own clock; the expiry is checked on the platform clock, as for hub tickets.
    public async Task<bool> IsOnlineAsync(Guid account, CancellationToken ct) =>
        long.TryParse(
            await cache.GetStringAsync(Key(account), ct), NumberStyles.None, CultureInfo.InvariantCulture, out var until)
        && until > time.GetUtcNow().ToUnixTimeMilliseconds();

    private static string Key(Guid account) => $"presence:{account:D}";
}

/// <summary>
/// The «онлайн» status on this API instance (E04-09, ADR-0231): renews the marks of the accounts connected here and tells
/// the connections that watch someone (<c>presence:&lt;account&gt;</c>) when what they may see changes. A status goes to one
/// connection at a time, never to a group: every watcher has an answer of their own.
/// </summary>
public sealed partial class PresenceMonitor : IDisposable
{
    public const string ChangedEvent = "presence.changed";

    /// <summary>How often the marks are renewed and the watched statuses are looked at again.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);

    /// <summary>How long an account stays online after its last connection is gone.</summary>
    public static readonly TimeSpan GracePeriod = PresenceMarks.Lifetime;

    /// <summary>A page watches one person; a connection that asks for more than this collects statuses.</summary>
    public const int MaxWatchesPerConnection = 20;

    // Calls to Redis go out together, but not without limit.
    private const int _batch = 500;

    private readonly ConcurrentDictionary<string, Connection> _connections = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _refresh = new(1, 1);
    private readonly PresenceMarks _marks;
    private readonly IHubContext<RealtimeHub, IRealtimeClient> _hub;
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<PresenceMonitor> _log;

    internal PresenceMonitor(
        PresenceMarks marks,
        IHubContext<RealtimeHub, IRealtimeClient> hub,
        IServiceScopeFactory scopes,
        ILogger<PresenceMonitor> log)
    {
        _marks = marks;
        _hub = hub;
        _scopes = scopes;
        _log = log;
    }

    /// <summary>Marks every account connected to this instance as online for another <see cref="GracePeriod"/>.</summary>
    public async Task RenewAsync(CancellationToken ct)
    {
        foreach (var accounts in _connections.Values.Select(c => c.Account).Distinct().Chunk(_batch))
        {
            await Task.WhenAll(accounts.Select(account => _marks.MarkAsync(account, ct)));
        }
    }

    /// <summary>Looks at every watched status again and sends those that changed for their watcher.</summary>
    public async Task RefreshAsync(CancellationToken ct)
    {
        await _refresh.WaitAsync(ct);
        try
        {
            // A watch without a first answer still belongs to the Subscribe that added it.
            var watches = _connections.Values
                .SelectMany(c => c.Watches.Values)
                .Where(w => w.Shown is not null)
                .ToList();
            var seen = await SeenAsync([.. watches.Select(w => w.Pair).Distinct()], ct);
            await Task.WhenAll(watches
                .Where(w => w.Shown != seen.Contains(w.Pair))
                .Select(w => SendAsync(w, seen.Contains(w.Pair))));
        }
        finally
        {
            _refresh.Release();
        }
    }

    public void Dispose() => _refresh.Dispose();

    // The status is a detail of the page: without the cache the connection still opens, and the next renewal marks it.
    internal async Task ConnectedAsync(string connectionId, Guid account, CancellationToken ct)
    {
        _connections[connectionId] = new Connection(account);
        try
        {
            await _marks.MarkAsync(account, ct);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            LogFailed(_log, error);
        }
    }

    internal void Disconnected(string connectionId)
    {
        if (_connections.TryRemove(connectionId, out var connection))
        {
            foreach (var watch in connection.Watches.Values)
            {
                watch.Stopped = true;
            }
        }
    }

    /// <summary>Starts a watch and sends its first status, online or not. <c>false</c> when the connection has too many.</summary>
    internal async Task<bool> WatchAsync(string connectionId, Guid account, CancellationToken ct)
    {
        if (!_connections.TryGetValue(connectionId, out var connection))
        {
            return false;
        }

        if (connection.Watches.ContainsKey(account))
        {
            return true;
        }

        // The hub runs the calls of one connection one by one, so the count does not race.
        if (connection.Watches.Count >= MaxWatchesPerConnection)
        {
            return false;
        }

        var watch = new Watch(connectionId, new PresencePair(connection.Account, account));
        connection.Watches[account] = watch;
        var online = false;
        try
        {
            online = (await SeenAsync([watch.Pair], ct)).Contains(watch.Pair);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // Not online until the next look.
            LogFailed(_log, error);
        }

        await SendAsync(watch, online);
        return true;
    }

    internal void Unwatch(string connectionId, Guid account)
    {
        if (_connections.TryGetValue(connectionId, out var connection)
            && connection.Watches.TryRemove(account, out var watch))
        {
            watch.Stopped = true;
        }
    }

    internal static void LogFailed(ILogger log, Exception error) => LogPassFailed(log, error);

    // The rules are asked only about those who are online, so offline people cost no query.
    private async Task<IReadOnlySet<PresencePair>> SeenAsync(IReadOnlyCollection<PresencePair> pairs, CancellationToken ct)
    {
        var online = new HashSet<Guid>();
        foreach (var accounts in pairs.Select(p => p.Account).Distinct().Chunk(_batch))
        {
            var states = await Task.WhenAll(accounts.Select(account => _marks.IsOnlineAsync(account, ct)));
            online.UnionWith(accounts.Where((_, i) => states[i]));
        }

        var asked = pairs.Where(p => online.Contains(p.Account)).ToList();
        if (asked.Count == 0)
        {
            return new HashSet<PresencePair>();
        }

        await using var scope = _scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IPresenceRules>().VisibleAsync(asked, ct);
    }

    private async Task SendAsync(Watch watch, bool online)
    {
        if (watch.Stopped)
        {
            return;
        }

        await _hub.Clients.Client(watch.ConnectionId).Receive(new RealtimeEvent(
            RealtimeTopic.Presence(watch.Pair.Account).Name, ChangedEvent, new PresenceStatus(online)));
        watch.Shown = online;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The online statuses were not updated; the next pass tries again")]
    private static partial void LogPassFailed(ILogger logger, Exception error);

    private sealed class Connection(Guid account)
    {
        public Guid Account { get; } = account;

        public ConcurrentDictionary<Guid, Watch> Watches { get; } = new();
    }

    private sealed class Watch(string connectionId, PresencePair pair)
    {
        private volatile object? _shown;
        private volatile bool _stopped;

        public string ConnectionId { get; } = connectionId;

        public PresencePair Pair { get; } = pair;

        /// <summary>What the connection was last told; <c>null</c> before the first answer.</summary>
        public bool? Shown
        {
            get => (bool?)_shown;
            set => _shown = value;
        }

        public bool Stopped
        {
            get => _stopped;
            set => _stopped = value;
        }
    }
}

/// <summary>
/// Runs <see cref="PresenceMonitor"/> every <see cref="PresenceMonitor.Interval"/>. The marks and the watches have a loop
/// each: a slow client or a slow database must not let the marks of everyone connected here run out.
/// </summary>
internal sealed class PresenceService(PresenceMonitor monitor, TimeProvider time, ILogger<PresenceMonitor> log)
    : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(RunAsync(monitor.RenewAsync, stoppingToken), RunAsync(monitor.RefreshAsync, stoppingToken));

    private async Task RunAsync(Func<CancellationToken, Task> pass, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(PresenceMonitor.Interval, time);
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                try
                {
                    await pass(ct);
                }
                catch (Exception error) when (error is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    PresenceMonitor.LogFailed(log, error);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The host is stopping; its marks run out on their own.
        }
    }
}
