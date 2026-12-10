using System.Diagnostics.Metrics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Platform.Telegram.Contracts;

namespace Platform.Telegram.Bridge;

/// <summary>
/// The core's view of the gateway (ADR-0258), on the meter <c>Platform.Telegram.Bridge</c> (ADR-0015): how long the gateway
/// has not answered, whether Telegram answers it, and the bridge's traffic both ways with the time an event spent in the
/// queue. The gateway may stand on another server and has no port, so only its answers through the queues tell that it
/// is up: <see cref="TelegramGatewayProbe"/> asks for one every <see cref="Interval"/>. The alert
/// <c>TelegramGatewayDown</c> of the stand fires on <see cref="SilenceName"/>.
/// </summary>
internal sealed class TelegramGatewayWatch
{
    public const string MeterName = "Platform.Telegram.Bridge";
    public const string SilenceName = "telegram.bridge.gateway.silence";
    public const string ConnectedName = "telegram.bridge.gateway.connected";
    public const string EventsName = "telegram.bridge.events";
    public const string EventDelayName = "telegram.bridge.event.delay";
    public const string CommandsName = "telegram.bridge.commands";

    /// <summary>How often the core asks the gateway how it is.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    private readonly Lock _lock = new();
    private readonly TimeProvider _time;
    private readonly DateTimeOffset _startedAt;
    private readonly Counter<long> _events;
    private readonly Histogram<double> _eventDelays;
    private readonly Counter<long> _commands;
    private DateTimeOffset? _reportedAt;
    private bool _connected;

    public TelegramGatewayWatch(TimeProvider time, IMeterFactory meters)
    {
        _time = time;
        _startedAt = time.GetUtcNow();
        var meter = meters.Create(MeterName);
        meter.CreateObservableGauge(
            SilenceName, () => Silence.TotalSeconds, "s", "Time since the gateway last answered the core, or since the start");
        meter.CreateObservableGauge(
            ConnectedName, () => Connected ? 1 : 0, description: "1 when the gateway answered lately and Telegram answers it");
        _events = meter.CreateCounter<long>(EventsName, "{event}", "Events of the gateway passed on to the core's bus");
        _eventDelays = meter.CreateHistogram<double>(
            EventDelayName, "s", "From the gateway's sending of an event to the core's bus taking it");
        _commands = meter.CreateCounter<long>(CommandsName, "{command}", "Commands of the core passed on to the gateway");
    }

    /// <summary>Since the last answer of the gateway this instance heard, or since its start.</summary>
    public TimeSpan Silence
    {
        get
        {
            lock (_lock)
            {
                return _time.GetUtcNow() - (_reportedAt ?? _startedAt);
            }
        }
    }

    /// <summary>The gateway answered within three intervals, and Telegram answered its last question.</summary>
    public bool Connected
    {
        get
        {
            lock (_lock)
            {
                return _connected && _reportedAt is { } at && _time.GetUtcNow() - at < 3 * Interval;
            }
        }
    }

    public void Reported(TelegramGatewayStatusReported status)
    {
        lock (_lock)
        {
            _reportedAt = _time.GetUtcNow();
            _connected = status.Connected;
        }
    }

    /// <param name="name">The short name of the event's message.</param>
    /// <param name="sentAt">When the gateway sent it, if the message tells.</param>
    public void EventRelayed(string name, DateTimeOffset? sentAt)
    {
        var tag = new KeyValuePair<string, object?>("event", name);
        _events.Add(1, tag);
        if (sentAt is { } sent)
        {
            var now = _time.GetUtcNow();
            _eventDelays.Record(now > sent ? (now - sent).TotalSeconds : 0, tag);
        }
    }

    public void CommandSent(string name) => _commands.Add(1, new KeyValuePair<string, object?>("command", name));
}

/// <summary>Asks the gateway how it is every <see cref="TelegramGatewayWatch.Interval"/>, directly through the bridge.</summary>
internal sealed partial class TelegramGatewayProbe(TelegramBridge bridge, TimeProvider time, ILogger<TelegramGatewayProbe> log)
    : BackgroundService
{
    private static readonly TimeSpan _sendTimeout = TimeSpan.FromSeconds(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                timeout.CancelAfter(_sendTimeout);
                await bridge.RequestStatusAsync(timeout.Token);
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                // The broker is away: the silence grows, and the alert tells of it.
                LogNotAsked(log, error);
            }

            await Task.Delay(TelegramGatewayWatch.Interval, time, stoppingToken);
        }
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "The Telegram gateway was not asked how it is")]
    private static partial void LogNotAsked(ILogger logger, Exception error);
}
