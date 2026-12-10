using System.Diagnostics.Metrics;
using Platform.Telegram.Contracts;

namespace Platform.Telegram.Gateway;

/// <summary>
/// How the gateway is, for the metrics of the meter <c>Platform.Telegram.Gateway</c> (ADR-0015) and for the answer to the
/// core (<see cref="TelegramGatewayStatusReported"/>).
/// </summary>
internal sealed class GatewayState
{
    public const string MeterName = "Platform.Telegram.Gateway";
    public const string UpdatesName = "telegram.gateway.updates";
    public const string FailuresName = "telegram.gateway.failures";
    public const string LagName = "telegram.gateway.lag";
    public const string ConnectedName = "telegram.gateway.connected";
    public const string SilenceName = "telegram.gateway.silence";
    public const string CommandsName = "telegram.gateway.commands";
    public const string CommandQueueTimeName = "telegram.gateway.command.queue_time";
    public const string CommandsActiveName = "telegram.gateway.commands.active";
    public const string SendWaitName = "telegram.gateway.send.wait";
    public const string SendsWaitingName = "telegram.gateway.sends.waiting";
    public const string SendsRateLimitedName = "telegram.gateway.sends.rate_limited";

    /// <summary>The <see cref="TelegramGatewayStatusReported.Problem"/> when the broker did not take an event.</summary>
    public const string DeliveryProblem = "delivery";

    private readonly Lock _lock = new();
    private readonly TimeProvider _time;
    private readonly string _source;
    private readonly DateTimeOffset _startedAt;
    private readonly Counter<long> _updates;
    private readonly Counter<long> _failures;
    private readonly Histogram<double> _lags;
    private readonly Counter<long> _commands;
    private readonly Histogram<double> _queueTimes;
    private readonly UpDownCounter<long> _activeCommands;
    private readonly Histogram<double> _sendWaits;
    private readonly UpDownCounter<long> _waitingSends;
    private readonly Counter<long> _rateLimitedSends;
    private bool _connected;
    private DateTimeOffset? _lastAnswerAt;
    private DateTimeOffset? _lastDeliveryAt;
    private TimeSpan? _lag;
    private string? _problem;

    public GatewayState(IUpdateSource source, TimeProvider time, IMeterFactory meters)
    {
        _time = time;
        _source = source.Name;
        _startedAt = time.GetUtcNow();
        var meter = meters.Create(MeterName);
        _updates = meter.CreateCounter<long>(UpdatesName, "{update}", "Updates of Telegram by outcome");
        _failures = meter.CreateCounter<long>(FailuresName, "{failure}", "Failed attempts to receive or pass on updates");
        _lags = meter.CreateHistogram<double>(LagName, "s", "From Telegram's time of an event to its delivery");
        meter.CreateObservableGauge(
            ConnectedName, () => Report(Guid.Empty).Connected ? 1 : 0, description: "1 when Telegram answered the last question");
        meter.CreateObservableGauge(SilenceName, Silence, "s", "Time since Telegram last answered, or since the start");
        _commands = meter.CreateCounter<long>(CommandsName, "{command}", "Commands of the core by command and outcome");
        _queueTimes = meter.CreateHistogram<double>(
            CommandQueueTimeName, "s", "From the core's sending of a command to the gateway taking it from the queue");
        _activeCommands = meter.CreateUpDownCounter<long>(
            CommandsActiveName, "{command}", "Commands taken from the queue and not yet answered");
        _sendWaits = meter.CreateHistogram<double>(
            SendWaitName, "s", "How long a message waited for Telegram's limits before it was sent");
        _waitingSends = meter.CreateUpDownCounter<long>(SendsWaitingName, "{message}", "Messages waiting for Telegram's limits");
        _rateLimitedSends = meter.CreateCounter<long>(
            SendsRateLimitedName, "{answer}", "Answers 429 of Telegram to a send: the message waits and is sent again");
    }

    public void Answered()
    {
        lock (_lock)
        {
            _connected = true;
            _lastAnswerAt = _time.GetUtcNow();
            // The broker's problem is over only when it takes an event.
            _problem = _problem == DeliveryProblem ? _problem : null;
        }
    }

    public void Delivered(GatewayEvent gatewayEvent)
    {
        var now = _time.GetUtcNow();
        var lag = now > gatewayEvent.OccurredAt ? now - gatewayEvent.OccurredAt : TimeSpan.Zero;
        lock (_lock)
        {
            _lastDeliveryAt = now;
            _lag = lag;
            _problem = null;
        }

        _lags.Record(lag.TotalSeconds);
        _updates.Add(1, new KeyValuePair<string, object?>("outcome", "delivered"));
    }

    public void Skipped(UpdateOutcome outcome) => _updates.Add(
        1, new KeyValuePair<string, object?>("outcome", outcome == UpdateOutcome.Malformed ? "malformed" : "ignored"));

    /// <param name="reason">The short name of the problem.</param>
    /// <param name="telegram">Whether it is Telegram's side that failed.</param>
    public void Failed(string reason, bool telegram)
    {
        lock (_lock)
        {
            _problem = reason;
            _connected = _connected && !telegram;
        }

        _failures.Add(1, new KeyValuePair<string, object?>("reason", reason));
    }

    /// <summary>
    /// A command of the core is taken from the queue: its time in the queue is recorded, and it counts as active until
    /// the returned handle ends it with its outcome.
    /// </summary>
    /// <param name="command">The short name of the command's message.</param>
    /// <param name="sentAt">When the core sent it, if the message tells.</param>
    public CommandRun CommandTaken(string command, DateTimeOffset? sentAt)
    {
        var tag = new KeyValuePair<string, object?>("command", command);
        if (sentAt is { } sent)
        {
            var now = _time.GetUtcNow();
            _queueTimes.Record(now > sent ? (now - sent).TotalSeconds : 0, tag);
        }

        _activeCommands.Add(1, tag);
        return new CommandRun(this, command);
    }

    /// <summary>A message begins to wait for Telegram's limits; the handle ends the wait.</summary>
    public SendWait SendWaiting() => new(this, _time.GetTimestamp());

    /// <summary>Telegram answered a send with 429.</summary>
    public void SendRateLimited() => _rateLimitedSends.Add(1);

    public TelegramGatewayStatusReported Report(Guid requestId)
    {
        lock (_lock)
        {
            return new TelegramGatewayStatusReported(
                requestId, _time.GetUtcNow(), _source, _connected, _lastAnswerAt, _lastDeliveryAt, _lag, _problem);
        }
    }

    private double Silence()
    {
        lock (_lock)
        {
            return (_time.GetUtcNow() - (_lastAnswerAt ?? _startedAt)).TotalSeconds;
        }
    }

    /// <summary>A command being answered; <see cref="Done"/> before the end marks it answered, otherwise it failed.</summary>
    internal sealed class CommandRun(GatewayState state, string command) : IDisposable
    {
        private bool _done;
        private bool _ended;

        public void Done() => _done = true;

        public void Dispose()
        {
            if (_ended)
            {
                return;
            }

            _ended = true;
            var tag = new KeyValuePair<string, object?>("command", command);
            state._activeCommands.Add(-1, tag);
            state._commands.Add(1, tag, new KeyValuePair<string, object?>("outcome", _done ? "answered" : "failed"));
        }
    }

    /// <summary>A message waiting for its turn under Telegram's limits.</summary>
    internal sealed class SendWait : IDisposable
    {
        private readonly GatewayState _state;
        private readonly long _started;
        private bool _ended;

        public SendWait(GatewayState state, long started)
        {
            _state = state;
            _started = started;
            state._waitingSends.Add(1);
        }

        public void Dispose()
        {
            if (_ended)
            {
                return;
            }

            _ended = true;
            _state._waitingSends.Add(-1);
            _state._sendWaits.Record(_state._time.GetElapsedTime(_started).TotalSeconds);
        }
    }
}
