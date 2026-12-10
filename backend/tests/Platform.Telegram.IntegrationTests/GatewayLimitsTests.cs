using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Platform.Telegram.Bridge;
using Platform.Telegram.Contracts;
using Platform.Telegram.Gateway;
using Platform.Telegram.Gateway.Announcements;
using Platform.Telegram.Gateway.Limits;
using Platform.Testing.Time;

namespace Platform.Telegram.IntegrationTests;

/// <summary>
/// E19-21 (#241, ADR-0258): Telegram's limits of sending (ADR-0003, Ф11) are kept by waiting, and a message is never lost
/// to them; the queues and their delays show on the meters; the core sees how long the gateway has been silent, which the
/// stand's alert <c>TelegramGatewayDown</c> watches.
/// </summary>
public sealed class GatewayLimitsTests : IDisposable
{
    private const long _channel = -1001000000241;

    private readonly ServiceProvider _services = new ServiceCollection().AddMetrics().BuildServiceProvider();
    private readonly FakeTimeProvider _time = TestClock.Create();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IMeterFactory Meters => _services.GetRequiredService<IMeterFactory>();

    public void Dispose() => _services.Dispose();

    [Fact]
    public async Task AChatGetsOneMessageASecond()
    {
        var limiter = Limiter();

        await limiter.WaitAsync(_channel, Ct);
        var second = limiter.WaitAsync(_channel, Ct);
        var other = limiter.WaitAsync(_channel - 1, Ct);

        Assert.True(other.IsCompleted);
        _time.Advance(TimeSpan.FromMilliseconds(999));
        Assert.False(second.IsCompleted);
        _time.Advance(TimeSpan.FromMilliseconds(1));
        await second;
    }

    [Fact]
    public async Task AllChatsTogetherGetThirtyMessagesASecond()
    {
        var limiter = Limiter();

        var sends = Enumerable.Range(0, SendLimiter.PerSecond + 1).Select(i => limiter.WaitAsync(_channel - i, Ct)).ToList();

        Assert.All(sends.Take(SendLimiter.PerSecond), s => Assert.True(s.IsCompleted));
        Assert.False(sends[^1].IsCompleted);
        _time.Advance(TimeSpan.FromMilliseconds(999));
        Assert.False(sends[^1].IsCompleted);
        _time.Advance(TimeSpan.FromMilliseconds(1));
        await sends[^1];
    }

    [Fact]
    public async Task AChatTelegramAskedToWaitGetsNothingUntilThen()
    {
        var limiter = Limiter();

        limiter.Hold(_channel, TimeSpan.FromSeconds(40));
        var held = limiter.WaitAsync(_channel, Ct);

        await limiter.WaitAsync(_channel - 1, Ct);
        _time.Advance(TimeSpan.FromSeconds(39));
        Assert.False(held.IsCompleted);
        _time.Advance(TimeSpan.FromSeconds(1));
        await held;
    }

    [Theory]
    [InlineData(null, 1, 1)]
    [InlineData(null, 4, 8)]
    [InlineData(null, 100, 300)]
    [InlineData(12, 3, 12)]
    [InlineData(3600, 1, 300)]
    public void TheWaitIsTelegramsOrADoublingPauseAndAtMostFiveMinutes(int? told, int tries, int seconds) =>
        Assert.Equal(
            TimeSpan.FromSeconds(seconds),
            AnnounceConsumer.Wait(told is { } t ? TimeSpan.FromSeconds(t) : null, tries));

    [Fact]
    public async Task AnAnnouncementWaitsAsLongAsTelegramAsksAndIsNotLost()
    {
        using var meters = new MeterReader(Meters);
        var state = State();
        var limiter = new SendLimiter(state, _time);
        // More waits in a row than the queue's retries and the old limit of five could take.
        var answers = Enumerable.Repeat<object>(
                new TelegramUnavailableException(TelegramUnavailableException.RateLimited, TimeSpan.FromSeconds(3)), 8)
            .Append(77)
            .ToArray();
        var announcer = new ScriptedAnnouncer(answers);
        var sink = new ListSink();
        var consumer = new AnnounceConsumer(announcer, new OwnMessages(_time), limiter, sink, _time);

        var answering = consumer.AnswerAsync(
            new SendTelegramAnnouncement(Guid.NewGuid(), _channel, "Т", "В", new Uri("https://example.org/u/-/1"), "Читать"), Ct);
        await Wait.UntilAsync(
            () =>
            {
                _time.Advance(TimeSpan.FromSeconds(1));
                return answering.IsCompleted;
            },
            "Telegram takes the announcement");
        await answering;

        Assert.Equal(9, announcer.Calls);
        var sent = Assert.IsType<TelegramAnnouncementSent>(Assert.Single(sink.Events).Message);
        Assert.Equal(77, sent.MessageId);
        Assert.Equal(8, meters.Sum(GatewayState.SendsRateLimitedName));
        Assert.Equal(9, meters.Count(GatewayState.SendWaitName));
        Assert.True(meters.Total(GatewayState.SendWaitName) >= 8 * 3);
        Assert.Equal(0, meters.Sum(GatewayState.SendsWaitingName));
    }

    [Fact]
    public void ACommandTellsItsTimeInTheQueueAndItsOutcome()
    {
        using var meters = new MeterReader(Meters);
        var state = State();

        using (var run = state.CommandTaken("CopyTelegramFile", _time.GetUtcNow() - TimeSpan.FromSeconds(12)))
        {
            Assert.Equal(1, meters.Sum(GatewayState.CommandsActiveName));
            run.Done();
        }

        using (state.CommandTaken("CopyTelegramFile", null))
        {
            // Fails: the queue's retries take it again.
        }

        Assert.Equal(12, meters.Total(GatewayState.CommandQueueTimeName));
        Assert.Equal(1, meters.Count(GatewayState.CommandQueueTimeName));
        Assert.Equal(0, meters.Sum(GatewayState.CommandsActiveName));
        Assert.Equal(1, meters.Sum(GatewayState.CommandsName, ("outcome", "answered")));
        Assert.Equal(1, meters.Sum(GatewayState.CommandsName, ("outcome", "failed")));
    }

    [Fact]
    public void TheCoreSeesHowLongTheGatewayIsSilent()
    {
        using var meters = new MeterReader(Meters);
        var watch = new TelegramGatewayWatch(_time, Meters);

        _time.Advance(TimeSpan.FromMinutes(4));
        Assert.Equal(240, meters.Observe(TelegramGatewayWatch.SilenceName));
        Assert.Equal(0, meters.Observe(TelegramGatewayWatch.ConnectedName));

        watch.Reported(Status(connected: true));
        _time.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(10, meters.Observe(TelegramGatewayWatch.SilenceName));
        Assert.Equal(1, meters.Observe(TelegramGatewayWatch.ConnectedName));

        // An old answer says nothing of now: the gateway stopped answering.
        _time.Advance(3 * TelegramGatewayWatch.Interval);
        Assert.Equal(0, meters.Observe(TelegramGatewayWatch.ConnectedName));

        watch.Reported(Status(connected: false));
        Assert.Equal(0, meters.Observe(TelegramGatewayWatch.SilenceName));
        Assert.Equal(0, meters.Observe(TelegramGatewayWatch.ConnectedName));
    }

    [Fact]
    public void TheBridgeCountsCommandsAndTheDelayOfEvents()
    {
        using var meters = new MeterReader(Meters);
        var watch = new TelegramGatewayWatch(_time, Meters);

        watch.CommandSent(nameof(ReportTelegramGatewayStatus));
        watch.EventRelayed(nameof(TelegramMessageReceived), _time.GetUtcNow() - TimeSpan.FromSeconds(5));

        Assert.Equal(1, meters.Sum(TelegramGatewayWatch.CommandsName));
        Assert.Equal(1, meters.Sum(TelegramGatewayWatch.EventsName));
        Assert.Equal(5, meters.Total(TelegramGatewayWatch.EventDelayName));
    }

    private static TelegramGatewayStatusReported Status(bool connected) =>
        new(Guid.Empty, DateTimeOffset.UnixEpoch, "Test", connected, null, null, null, null);

    private GatewayState State() => new(new FakeUpdateSourceStub(), _time, Meters);

    private SendLimiter Limiter() => new(State(), _time);

    internal sealed class FakeUpdateSourceStub : IUpdateSource
    {
        public string Name => "Test";

        public Task<IReadOnlyList<TelegramUpdate>> ReceiveAsync(long? offset, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<TelegramUpdate>>([]);
    }

    private sealed class ScriptedAnnouncer(params object[] answers) : ITelegramAnnouncer
    {
        public int Calls { get; private set; }

        public Task<int> SendAsync(SendTelegramAnnouncement command, CancellationToken ct) =>
            answers[Calls++] switch
            {
                Exception error => throw error,
                int message => Task.FromResult(message),
                _ => throw new InvalidOperationException(),
            };
    }

    private sealed class ListSink : IEventSink
    {
        public List<GatewayEvent> Events { get; } = [];

        public Task DeliverAsync(GatewayEvent gatewayEvent, CancellationToken ct)
        {
            Events.Add(gatewayEvent);
            return Task.CompletedTask;
        }
    }
}

/// <summary>The measurements of the instruments of one <see cref="IMeterFactory"/>, by name.</summary>
internal sealed class MeterReader : IDisposable
{
    private readonly MeterListener _listener = new();
    private readonly List<(string Name, double Value, KeyValuePair<string, object?>[] Tags)> _measured = [];

    public MeterReader(IMeterFactory scope)
    {
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Scope == scope)
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _listener.SetMeasurementEventCallback<long>((i, value, tags, _) => Add(i.Name, value, tags));
        _listener.SetMeasurementEventCallback<int>((i, value, tags, _) => Add(i.Name, value, tags));
        _listener.SetMeasurementEventCallback<double>((i, value, tags, _) => Add(i.Name, value, tags));
        _listener.Start();
    }

    /// <summary>The sum of a counter's measurements, with the given tag if any.</summary>
    public double Sum(string name, (string Key, string Value)? tag = null) =>
        Measured(name, tag).Sum(m => m.Value);

    /// <summary>The sum of a histogram's measurements.</summary>
    public double Total(string name) => Sum(name);

    public int Count(string name) => Measured(name, null).Count();

    /// <summary>The value a gauge shows now.</summary>
    public double Observe(string name)
    {
        lock (_measured)
        {
            _measured.RemoveAll(m => m.Name == name);
        }

        _listener.RecordObservableInstruments();
        return Measured(name, null).Last().Value;
    }

    public void Dispose() => _listener.Dispose();

    private IEnumerable<(string Name, double Value, KeyValuePair<string, object?>[] Tags)> Measured(
        string name, (string Key, string Value)? tag)
    {
        lock (_measured)
        {
            return [.. _measured.Where(m => m.Name == name
                && (tag is not { } t || m.Tags.Any(p => p.Key == t.Key && Equals(p.Value, t.Value))))];
        }
    }

    private void Add(string name, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        lock (_measured)
        {
            _measured.Add((name, value, tags.ToArray()));
        }
    }
}
