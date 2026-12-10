using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Platform.Telegram.Gateway;
using Platform.Telegram.Gateway.Announcements;
using Platform.Testing.Time;

namespace Platform.Telegram.IntegrationTests;

/// <summary>The rules of the gateway's loop (ADR-0236): an update is confirmed only after the broker took its event.</summary>
public sealed class UpdatePollerTests
{
    [Theory]
    [InlineData(1, 0.5, 1)]
    [InlineData(3, 2, 4)]
    [InlineData(7, 30, 60)]
    [InlineData(1000, 30, 60)]
    public void ThePauseDoublesUpToAMinute(int failures, double shortest, double longest)
    {
        Assert.Equal(longest, UpdatePoller.Pause(failures, null, 0).TotalSeconds);
        Assert.Equal(shortest, UpdatePoller.Pause(failures, null, 1).TotalSeconds);
    }

    [Fact]
    public void TelegramsOwnPauseIsNeverShortened()
    {
        var told = TimeSpan.FromSeconds(300);

        Assert.Equal(told, UpdatePoller.Pause(1, told, 0));
        Assert.Equal(told + TimeSpan.FromSeconds(1), UpdatePoller.Pause(20, told, 1));
    }

    [Fact]
    public async Task UpdatesAreConfirmedAfterTheirDeliveryInOrder()
    {
        await using var run = new Run([Updates(Event(12), Event(11), Ignored(13)), Updates(Event(14)), Updates()]);

        await run.UntilAsync(() => run.Source.Offsets.Count == 4);

        Assert.Equal([11, 12, 14], run.Sink.Delivered);
        Assert.Equal([null, 14, 15, null], run.Source.Offsets); // After an empty answer the number is not kept.
    }

    [Fact]
    public async Task AnEventTheBrokerDidNotTakeIsAskedForAgain()
    {
        var rest = Updates(Event(2), Event(3));
        await using var run = new Run([Updates(Event(1), Event(2), Event(3)), rest, rest]);
        run.Sink.FailuresOf[2] = 2;

        await run.UntilAsync(() => run.Source.Offsets.Count == 4);

        Assert.Equal([1, 2, 3], run.Sink.Delivered);
        Assert.Equal([null, 2, 2, 4], run.Source.Offsets);
    }

    [Fact]
    public async Task TelegramsWaitIsObservedAndTheOffsetKept()
    {
        await using var run = new Run(
            [Updates(Event(5)), new TelegramUnavailableException("rate_limited", TimeSpan.FromSeconds(40)), Updates(Event(6))]);
        await run.UntilAsync(() => run.State.Report(Guid.Empty).Problem == "rate_limited", advance: false);
        Assert.False(run.State.Report(Guid.Empty).Connected);

        // The state changes a moment before the pause begins.
        await Task.Delay(100, TestContext.Current.CancellationToken);
        run.Time.Advance(TimeSpan.FromSeconds(39));
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Equal(2, run.Source.Offsets.Count);

        run.Time.Advance(TimeSpan.FromSeconds(2));
        await run.UntilAsync(() => run.State.Report(Guid.Empty).Connected && run.Sink.Delivered.Contains(6), advance: false);
        Assert.Equal([null, 6, 6], run.Source.Offsets.Take(3));
        Assert.Null(run.State.Report(Guid.Empty).Problem);
    }

    [Fact]
    public async Task AnUpdateThatCannotBeReadDoesNotHoldTheOthers()
    {
        var counted = new Dictionary<string, long>();
        using var listener = new MeterListener();
        await using var run = new Run([Updates(new TelegramUpdate(1, UpdateOutcome.Malformed), Event(2))]);
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Scope == run.Meters && instrument.Name == GatewayState.UpdatesName)
            {
                l.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, value, tags, _) =>
        {
            lock (counted)
            {
                var outcome = (string)tags[0].Value!;
                counted[outcome] = counted.GetValueOrDefault(outcome) + value;
            }
        });
        listener.Start();

        await run.UntilAsync(() => run.Source.Offsets.Count == 2);

        Assert.Equal([2], run.Sink.Delivered);
        Assert.Equal(3, run.Source.Offsets[^1]);
        Assert.Equal((1, 1), (counted["malformed"], counted["delivered"]));
    }

    [Fact]
    public async Task TheStatusTellsTheLastDeliveryAndItsLag()
    {
        await using var run = new Run([Updates(Event(1, TestClock.Start - TimeSpan.FromSeconds(7)))]);

        await run.UntilAsync(() => run.Source.Offsets.Count == 2, advance: false);

        var status = run.State.Report(Guid.Empty);
        Assert.Equal(("Test", true, null), (status.Source, status.Connected, status.Problem));
        Assert.Equal(TestClock.Start, status.LastAnswerAt);
        Assert.Equal(TestClock.Start, status.LastDeliveryAt);
        Assert.Equal(TimeSpan.FromSeconds(7), status.Lag);
    }

    private static TelegramUpdate Event(long id, DateTimeOffset? at = null) =>
        new(id, UpdateOutcome.Event, new GatewayEvent(Guid.NewGuid(), id, at ?? TestClock.Start));

    private static TelegramUpdate Ignored(long id) => new(id, UpdateOutcome.Ignored);

    private static TelegramUpdate[] Updates(params TelegramUpdate[] updates) => updates;

    /// <summary>The poller on a source that gives the answers one after another and then waits for ever.</summary>
    private sealed class Run : IAsyncDisposable
    {
        private readonly ServiceProvider _services = new ServiceCollection().AddMetrics().BuildServiceProvider();
        private readonly UpdatePoller _poller;
        private bool _started;

        public Run(IReadOnlyList<object> answers)
        {
            Source = new ScriptedSource(answers);
            Meters = _services.GetRequiredService<IMeterFactory>();
            State = new GatewayState(Source, Time, Meters);
            _poller = new UpdatePoller(Source, Sink, State, new OwnMessages(Time), Time, NullLogger<UpdatePoller>.Instance);
        }

        public FakeTimeProvider Time { get; } = TestClock.Create();

        public ScriptedSource Source { get; }

        public RecordingSink Sink { get; } = new();

        public GatewayState State { get; }

        public IMeterFactory Meters { get; }

        public async Task UntilAsync(Func<bool> condition, bool advance = true)
        {
            if (!_started)
            {
                _started = true;
                await _poller.StartAsync(TestContext.Current.CancellationToken);
            }

            await Wait.UntilAsync(
                () =>
                {
                    if (advance)
                    {
                        Time.Advance(TimeSpan.FromSeconds(1));
                    }

                    return condition();
                },
                "the poller gets there");
        }

        public async ValueTask DisposeAsync()
        {
            await _poller.StopAsync(CancellationToken.None);
            _poller.Dispose();
            await _services.DisposeAsync();
        }
    }

    private sealed class ScriptedSource(IReadOnlyList<object> answers) : IUpdateSource
    {
        private readonly List<long?> _offsets = [];

        public string Name => "Test";

        public IReadOnlyList<long?> Offsets
        {
            get
            {
                lock (_offsets)
                {
                    return [.. _offsets];
                }
            }
        }

        public async Task<IReadOnlyList<TelegramUpdate>> ReceiveAsync(long? offset, CancellationToken ct)
        {
            int call;
            lock (_offsets)
            {
                call = _offsets.Count;
                _offsets.Add(offset);
            }

            if (call >= answers.Count)
            {
                await Task.Delay(Timeout.Infinite, ct);
            }

            return answers[call] is Exception error ? throw error : (IReadOnlyList<TelegramUpdate>)answers[call];
        }
    }

    private sealed class RecordingSink : IEventSink
    {
        private readonly List<long> _delivered = [];

        public Dictionary<long, int> FailuresOf { get; } = [];

        public IReadOnlyList<long> Delivered
        {
            get
            {
                lock (_delivered)
                {
                    return [.. _delivered];
                }
            }
        }

        public Task DeliverAsync(GatewayEvent gatewayEvent, CancellationToken ct)
        {
            var id = (long)gatewayEvent.Message;
            if (FailuresOf.GetValueOrDefault(id) is var left and > 0)
            {
                FailuresOf[id] = left - 1;
                throw new TimeoutException("the broker is away");
            }

            lock (_delivered)
            {
                _delivered.Add(id);
            }

            return Task.CompletedTask;
        }
    }
}

internal static class Wait
{
    /// <summary>Waits until <paramref name="condition"/> holds; fails after <paramref name="seconds"/>.</summary>
    public static async Task UntilAsync(Func<bool> condition, string because, int seconds = 60)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(watch.Elapsed.TotalSeconds < seconds, $"timed out after {seconds} s waiting until {because}");
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
    }
}
