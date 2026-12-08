using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Platform.Modules.Posts;

namespace Platform.Analytics.IntegrationTests;

/// <summary>
/// E16-18: the events wait in the buffer while the analytics database is away, within a limit, and are delivered when it
/// is back (ADR-0234). Without Docker: the database is its fake.
/// </summary>
public sealed class AnalyticsDeliveryTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task EventsWaitForADatabaseThatIsDownAndArriveOnce()
    {
        var memory = new InMemoryAnalyticsSink();
        var sink = new FaultySink(memory) { Down = true };
        await using var host = new AnalyticsHost(sink);
        await host.Events.AppendAsync(ViewEvents.Stream, "first", Rows(3), Ct);

        Assert.False(await host.DeliverAsync(Ct));
        await host.Events.AppendAsync(ViewEvents.Stream, "second", Rows(2), Ct);
        Assert.False(await host.DeliverAsync(Ct));
        Assert.Empty(memory.Rows(ViewEvents.Stream));
        Assert.Equal(2, host.Metric(AnalyticsMetrics.FailuresName));

        sink.Down = false;
        host.Time.Advance(AnalyticsDelivery.Lease + TimeSpan.FromSeconds(1));
        Assert.True(await host.DeliverAsync(Ct));
        host.Time.Advance(AnalyticsDelivery.Lease + TimeSpan.FromSeconds(1));
        Assert.True(await host.DeliverAsync(Ct));
        Assert.Equal(5, memory.Rows(ViewEvents.Stream).Count);
        Assert.Equal(5, host.Metric(AnalyticsMetrics.DeliveredName));
        Assert.Equal(0, host.Metric(AnalyticsMetrics.DroppedName));
    }

    [Fact]
    public async Task RowsAppendedAgainWithTheSameMarkGoOnce()
    {
        await using var host = new AnalyticsHost();
        await host.Events.AppendAsync(ViewEvents.Stream, "batch", Rows(2), Ct);
        await host.Events.AppendAsync(ViewEvents.Stream, "batch", Rows(2), Ct);

        Assert.True(await host.DeliverAsync(Ct));

        Assert.Equal(2, host.Metric(AnalyticsMetrics.DeliveredName));
    }

    [Fact]
    public async Task AFullBufferDropsTheNewestEventsAndCountsThem()
    {
        var memory = new InMemoryAnalyticsSink();
        var sink = new FaultySink(memory) { Down = true };
        await using var host = new AnalyticsHost(sink, (AnalyticsSettings.MaxPendingKey, "4"));
        await host.Events.AppendAsync(ViewEvents.Stream, "first", Rows(3), Ct);
        // The claimed batch that failed still takes its place.
        Assert.False(await host.DeliverAsync(Ct));

        await host.Events.AppendAsync(ViewEvents.Stream, "second", Rows(3), Ct);

        Assert.Equal(2, host.Metric(AnalyticsMetrics.DroppedName));
        sink.Down = false;
        host.Time.Advance(AnalyticsDelivery.Lease + TimeSpan.FromSeconds(1));
        Assert.True(await host.DeliverAsync(Ct));
        Assert.Equal(4, memory.Rows(ViewEvents.Stream).Count);
    }

    [Fact]
    public async Task ALargeBatchGoesInSeveralInserts()
    {
        var sink = new FaultySink(new InMemoryAnalyticsSink());
        await using var host = new AnalyticsHost(sink);
        await host.Events.AppendAsync(ViewEvents.Stream, "large", Rows(AnalyticsDelivery.InsertSize + 1), Ct);

        Assert.True(await host.DeliverAsync(Ct));

        Assert.Equal(2, sink.Calls);
        Assert.Equal(AnalyticsDelivery.InsertSize + 1, host.Metric(AnalyticsMetrics.DeliveredName));
    }

    [Fact]
    public async Task TheServiceStartsWithoutTheDatabaseAndKeepsTrying()
    {
        var sink = new FaultySink(new InMemoryAnalyticsSink()) { Down = true };
        await using var host = new AnalyticsHost(sink);
        await host.Events.AppendAsync(ViewEvents.Stream, "first", Rows(1), Ct);
        var service = host.Services.GetServices<IHostedService>().OfType<AnalyticsDeliveryService>().Single();

        await service.StartAsync(Ct);
        while (sink.Calls < 3)
        {
            host.Time.Advance(AnalyticsDeliveryService.MaxPause);
            await Task.Delay(10, Ct);
        }

        sink.Down = false;
        while (host.Metric(AnalyticsMetrics.DeliveredName) == 0)
        {
            host.Time.Advance(AnalyticsDeliveryService.MaxPause);
            await Task.Delay(10, Ct);
        }

        await service.StopAsync(Ct);
        Assert.Equal(1, host.Metric(AnalyticsMetrics.DeliveredName));
    }

    [Theory]
    [InlineData(5, 5, false, 10)]
    [InlineData(5, 160, false, 300)]
    [InlineData(5, 300, false, 300)]
    [InlineData(5, 300, true, 5)]
    [InlineData(600, 600, false, 600)]
    public void ThePauseDoublesWhileTheDeliveryFails(int interval, int last, bool succeeded, int expected) =>
        Assert.Equal(
            TimeSpan.FromSeconds(expected),
            AnalyticsDeliveryService.NextPause(TimeSpan.FromSeconds(interval), TimeSpan.FromSeconds(last), succeeded));

    [Theory]
    [InlineData(AnalyticsSettings.ProviderKey, "")]
    [InlineData(AnalyticsSettings.ProviderKey, "Off")]
    public async Task WithoutAProviderNothingIsKeptOrSent(string key, string value)
    {
        await using var host = new AnalyticsHost(settings: (key, value));

        Assert.False(host.Events.Enabled);
        await host.Events.AppendAsync(ViewEvents.Stream, "first", Rows(1), Ct);
        Assert.Empty(host.Services.GetServices<IHostedService>().OfType<AnalyticsDeliveryService>());
        Assert.Null(host.Services.GetService<IAnalyticsSink>());
    }

    [Theory]
    [InlineData(AnalyticsSettings.ProviderKey, "Postgres")]
    [InlineData(AnalyticsSettings.MaxPendingKey, "0")]
    [InlineData(AnalyticsSettings.DeliverySecondsKey, "often")]
    public void AWrongSettingStopsTheHost(string key, string value)
    {
        var error = Assert.Throws<InvalidOperationException>(() => new AnalyticsHost(settings: (key, value)));

        Assert.Contains(key, error.Message, StringComparison.Ordinal);
    }

    internal static List<ViewEventRow> Rows(int count, DateTimeOffset? at = null) =>
        [.. Enumerable.Range(0, count).Select(_ => ViewEventRow.Create(
            ViewEvents.Open, Guid.CreateVersion7(), Guid.CreateVersion7(), at ?? DateTimeOffset.UtcNow))];
}
