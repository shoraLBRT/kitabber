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

    /// <summary>The <see cref="TelegramGatewayStatusReported.Problem"/> when the broker did not take an event.</summary>
    public const string DeliveryProblem = "delivery";

    private readonly Lock _lock = new();
    private readonly TimeProvider _time;
    private readonly string _source;
    private readonly DateTimeOffset _startedAt;
    private readonly Counter<long> _updates;
    private readonly Counter<long> _failures;
    private readonly Histogram<double> _lags;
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
}
