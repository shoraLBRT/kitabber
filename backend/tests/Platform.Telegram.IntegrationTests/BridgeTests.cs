using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using MassTransit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Platform.Messaging;
using Platform.Telegram.Bridge;
using Platform.Telegram.Contracts;
using Platform.Telegram.Gateway;
using Platform.Telegram.Gateway.Fake;
using Platform.Testing.Observability;

namespace Platform.Telegram.IntegrationTests;

/// <summary>
/// E19-02 (#219): the real gateway host, a local server in Telegram's place and the core's side of the bridge, on a real
/// broker. Whatever goes away for a while, every post reaches the core, in order.
/// </summary>
public sealed class BridgeTests(BridgeBroker broker, TlsBroker tls)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)] // The gateway beside the core, as on a developer's machine: one virtual host for everything.
    public async Task TheFakeGatewayPlaysTheWholeLifeOfAChannelIntoTheCore(bool shared)
    {
        var ct = TestContext.Current.CancellationToken;
        var bridge = shared ? (Core: broker.Core, Gateway: broker.Core) : await broker.CreateBridgeAsync();
        using var core = await Core.StartAsync(broker.Core, bridge.Core);

        using var gateway = Gateway(bridge.Gateway, ("Telegram:Gateway:Provider", "Fake"));
        await gateway.StartAsync(ct);

        var expected = TelegramScenario.Names
            .SelectMany(n => TelegramScenario.Load(n).Events(default))
            .Select(e => (Guid?)e.Id)
            .ToList();
        await Wait.UntilAsync(() => core.Received.Count >= expected.Count, "every event of the scenarios arrives");
        Assert.Equal(expected.Order(), core.Received.Select(r => r.Id).Order());
        await gateway.StopAsync(ct);
    }

    [Fact]
    public async Task TheGatewayAnswersTheCoreWhileTelegramIsAway()
    {
        var ct = TestContext.Current.CancellationToken;
        var bridge = await broker.CreateBridgeAsync();
        using var core = await Core.StartAsync(broker.Core, bridge.Core);
        var request = Guid.NewGuid();

        // The command waits for a gateway that does not run yet. Nobody listens at the address of its Telegram.
        await core.UseGatewayAsync(g => g.RequestStatusAsync(request, ct));
        using var gateway = Gateway(bridge.Gateway, BotApi("http://127.0.0.1:1"));
        await gateway.StartAsync(ct);
        await Wait.UntilAsync(() => core.Statuses.Any(s => s.RequestId == request), "the first answer arrives");

        await Wait.UntilAsync(() => State(gateway).Problem == "network", "the gateway notices that Telegram is away");
        var second = Guid.NewGuid();
        await core.UseGatewayAsync(g => g.RequestStatusAsync(second, ct));
        await Wait.UntilAsync(() => core.Statuses.Any(s => s.RequestId == second), "the second answer arrives");

        var status = core.Statuses.Single(s => s.RequestId == second);
        Assert.Equal(("BotApi", false, "network"), (status.Source, status.Connected, status.Problem));
        Assert.Null(status.LastAnswerAt);
        await gateway.StopAsync(ct);
    }

    [Fact]
    public async Task TheCoreWatchesTheGatewayAndBothSidesMeasureTheQueues()
    {
        var ct = TestContext.Current.CancellationToken;
        var bridge = await broker.CreateBridgeAsync();
        using var core = await Core.StartAsync(broker.Core, bridge.Core);
        using var gateway = Gateway(bridge.Gateway, ("Telegram:Gateway:Provider", "Fake"));
        using var gatewayMeters = new MeterReader(gateway.Services.GetRequiredService<IMeterFactory>());
        using var coreMeters = new MeterReader(core.Services.GetRequiredService<IMeterFactory>());
        var watch = core.Services.GetRequiredService<TelegramGatewayWatch>();
        await gateway.StartAsync(ct);

        // The core asks by itself (ADR-0258); the gateway's answer ends the silence.
        await Wait.UntilAsync(() => watch.Connected, "the core hears the gateway");
        Assert.True(watch.Silence < TelegramGatewayWatch.Interval);

        var request = Guid.NewGuid();
        await core.UseGatewayAsync(g => g.RequestStatusAsync(request, ct));
        await Wait.UntilAsync(() => core.Statuses.Any(s => s.RequestId == request), "the answer arrives");
        await Wait.UntilAsync(
            () => coreMeters.Sum(TelegramGatewayWatch.EventsName, ("event", nameof(TelegramGatewayStatusReported))) >= 1,
            "the bridge counts the answer");
        Assert.True(coreMeters.Sum(TelegramGatewayWatch.CommandsName, ("command", nameof(ReportTelegramGatewayStatus))) >= 1);
        Assert.True(coreMeters.Count(TelegramGatewayWatch.EventDelayName) >= 1);
        Assert.True(gatewayMeters.Sum(GatewayState.CommandsName, ("outcome", "answered")) >= 2);
        Assert.True(gatewayMeters.Count(GatewayState.CommandQueueTimeName) >= 2);
        await gateway.StopAsync(ct);
    }

    [Fact]
    public async Task PostsOutliveTelegramsFailuresAndARestartOfTheGateway()
    {
        var ct = TestContext.Current.CancellationToken;
        var bridge = await broker.CreateBridgeAsync();
        await using var telegram = await FakeTelegramServer.StartAsync();
        using var core = await Core.StartAsync(broker.Core, bridge.Core);
        var telemetry = new TestTelemetry();
        telegram.Fail(429, """{"ok":false,"error_code":429,"description":"Too Many Requests","parameters":{"retry_after":1}}""");
        telegram.Cut();
        telegram.Post(Enumerable.Range(1, 150));

        using (var gateway = Gateway(bridge.Gateway, telemetry, BotApi(telegram.Url)))
        {
            await gateway.StartAsync(ct);
            await Wait.UntilAsync(() => core.Posts.Count >= 20, "the first posts arrive");
            await gateway.StopAsync(ct); // In the middle of the work.
        }

        telegram.Post(Enumerable.Range(151, 20));
        using (var gateway = Gateway(bridge.Gateway, telemetry, BotApi(telegram.Url)))
        {
            await gateway.StartAsync(ct);
            await Wait.UntilAsync(() => core.Posts.Contains(170), "the last post arrives");
            await Wait.UntilAsync(() => telegram.Unconfirmed.Count == 0, "Telegram may forget all of them");
            await gateway.StopAsync(ct);
        }

        // A post sent just before the stop may come twice: under the same id, which the inbox of a consumer knows.
        Assert.Equal(Enumerable.Range(1, 170), core.Received.DistinctBy(r => r.Id).Select(r => r.MessageId!.Value).Order());
        AssertNothingPrivate(telemetry);
    }

    [Fact]
    public async Task PostsWaitAtTelegramWhileTheBrokerIsDown()
    {
        var ct = TestContext.Current.CancellationToken;
        var bridge = await broker.CreateBridgeAsync();
        await using var telegram = await FakeTelegramServer.StartAsync();
        using var gateway = Gateway(bridge.Gateway, BotApi(telegram.Url));

        // The gateway starts without the broker.
        await broker.StopAsync();
        telegram.Post(Enumerable.Range(1, 30));
        await gateway.StartAsync(ct);
        await Wait.UntilAsync(() => telegram.Requests.Count > 0, "the gateway reads the posts");
        await Task.Delay(TimeSpan.FromSeconds(2), ct);
        Assert.Equal(30, telegram.Unconfirmed.Count);

        await broker.StartAsync();
        using var core = await Core.StartAsync(broker.Core, bridge.Core);
        await Wait.UntilAsync(() => core.Posts.Contains(30), "the posts arrive after the broker's start", seconds: 120);

        // It goes away under a gateway and a core that run.
        await Wait.UntilAsync(() => telegram.Unconfirmed.Count == 0, "Telegram may forget the first posts");
        await broker.StopAsync();
        telegram.Post(Enumerable.Range(31, 30));
        await Task.Delay(TimeSpan.FromSeconds(3), ct);
        Assert.Equal(30, telegram.Unconfirmed.Count);

        await broker.StartAsync();
        await Wait.UntilAsync(() => core.Posts.Contains(60), "the posts arrive after the outage", seconds: 120);
        await Wait.UntilAsync(() => telegram.Unconfirmed.Count == 0, "Telegram may forget all of them");
        Assert.Equal(Enumerable.Range(1, 60), core.Received.DistinctBy(r => r.Id).Select(r => r.MessageId!.Value).Order());
        await gateway.StopAsync(ct);
    }

    [Fact]
    public async Task PostsWaitInTheQueueWhileTheCoreIsDownAndKeepTheirOrder()
    {
        var ct = TestContext.Current.CancellationToken;
        var bridge = await broker.CreateBridgeAsync();
        await using var telegram = await FakeTelegramServer.StartAsync();
        telegram.Post(Enumerable.Range(1, 120));

        // The core has never been connected: the queue is made by the gateway.
        using (var gateway = Gateway(bridge.Gateway, BotApi(telegram.Url)))
        {
            await gateway.StartAsync(ct);
            await Wait.UntilAsync(() => telegram.Unconfirmed.Count == 0, "the queue has taken every post");
            await gateway.StopAsync(ct);
        }

        Assert.Equal(120, (await broker.QueuesAsync(bridge.Core))[TelegramQueues.Events]);
        var relayed = new OrderedBus();
        using var bridgeHost = relayed.Bridge(bridge.Core);
        await bridgeHost.StartAsync(ct);
        await Wait.UntilAsync(() => relayed.Posts.Count >= 120, "the core has read the queue");
        await bridgeHost.StopAsync(ct);

        Assert.Equal(Enumerable.Range(1, 120), relayed.Posts);
    }

    [Fact]
    public async Task AnEventTheCoreCouldNotPublishStaysInTheQueueWhenItStops()
    {
        var ct = TestContext.Current.CancellationToken;
        var bridge = await broker.CreateBridgeAsync();
        await using var telegram = await FakeTelegramServer.StartAsync();
        telegram.Post(1, 2, 3);
        using var gateway = Gateway(bridge.Gateway, BotApi(telegram.Url));
        await gateway.StartAsync(ct);

        var broken = new OrderedBus { Broken = true };
        using (var first = broken.Bridge(bridge.Core))
        {
            await first.StartAsync(ct);
            await Wait.UntilAsync(() => broken.Attempts >= 2, "the event is tried again");
            await first.StopAsync(ct);
        }

        var repaired = new OrderedBus();
        using var second = repaired.Bridge(bridge.Core);
        await second.StartAsync(ct);
        await Wait.UntilAsync(() => repaired.Posts.Count >= 3, "the next start delivers what was left");
        Assert.Equal([1, 2, 3], repaired.Posts);
        Assert.DoesNotContain(TelegramQueues.Events + "_error", (await broker.QueuesAsync(bridge.Core)).Keys);
        await second.StopAsync(ct);
        await gateway.StopAsync(ct);
    }

    [Fact]
    public async Task TheConnectionIsMutuallyAuthenticatedOverTls()
    {
        var ct = TestContext.Current.CancellationToken;
        var connection = tls.ConnectionString;
        var client = tls.Authority.Issue("telegram-gateway");
        (string, string)[] trusted =
        [
            ("Telegram:RabbitMq:CaFile", tls.Authority.CaFile),
            ("Telegram:RabbitMq:CertificateFile", client.CertificateFile),
            ("Telegram:RabbitMq:KeyFile", client.KeyFile),
        ];
        await using var telegram = await FakeTelegramServer.StartAsync();
        telegram.Post(1, 2, 3);

        // Neither a broker of another authority nor a gateway without a certificate gets a connection.
        var stranger = new TestAuthority("Stranger");
        foreach (var wrong in new[] { [("Telegram:RabbitMq:CaFile", stranger.CaFile), .. trusted[1..]], trusted[..1] })
        {
            using var refused = Gateway(connection, [.. BotApi(telegram.Url), .. wrong]);
            await refused.StartAsync(ct);
            await Wait.UntilAsync(() => telegram.Requests.Count > 0, "the gateway has posts to deliver");
            await Task.Delay(TimeSpan.FromSeconds(3), ct);
            Assert.Null(State(refused).LastDeliveryAt);
            await refused.StopAsync(ct);
        }

        Assert.Equal(3, telegram.Unconfirmed.Count);
        using var gateway = Gateway(connection, [.. BotApi(telegram.Url), .. trusted]);
        await gateway.StartAsync(ct);
        await Wait.UntilAsync(() => telegram.Unconfirmed.Count == 0, "the posts are delivered");
        await gateway.StopAsync(ct);
    }

    internal static IHost Gateway(string connection, params (string Key, string Value)[] settings) =>
        Gateway(connection, new TestTelemetry(), settings);

    internal static IHost Gateway(string connection, TestTelemetry telemetry, params (string Key, string Value)[] settings)
    {
        var builder = GatewayHost.CreateBuilder(
        [
            "--environment", "Test",
            $"--ConnectionStrings:TelegramRabbitMq={connection}",
            .. settings.Select(s => $"--{s.Key}={s.Value}"),
        ]);
        builder.Logging.ClearProviders().AddOpenTelemetry(o => o.IncludeFormattedMessage = true).SetMinimumLevel(LogLevel.Trace);
        telemetry.Register(builder.Services);
        return builder.Build();
    }

    internal static (string, string)[] BotApi(string url) =>
        [("Telegram:Gateway:BotToken", FakeTelegramServer.Token), ("Telegram:Gateway:ApiUrl", url)];

    private static TelegramGatewayStatusReported State(IHost gateway) =>
        gateway.Services.GetRequiredService<GatewayState>().Report(Guid.Empty);

    private static void AssertNothingPrivate(TestTelemetry telemetry)
    {
        Assert.Contains(telemetry.Logs, l => l.Message!.Contains("rate_limited", StringComparison.Ordinal));
        Assert.Contains(telemetry.Spans, s => s.Source == "MassTransit");
        Assert.All(telemetry.Logs, l =>
        {
            var text = $"{l.Message} {l.Exception}";
            Assert.DoesNotContain("fixture-token", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Секретный", text, StringComparison.Ordinal);
        });
        Assert.DoesNotContain(telemetry.Spans, s => s.Source.StartsWith("System.Net.Http", StringComparison.Ordinal));
    }
}

/// <summary>What a consumer of the core got.</summary>
internal sealed record Received(Guid? Id, int? MessageId);

/// <summary>The core: its bus in <c>/</c> with a consumer of the events, as a module has, and the bridge of the workers.</summary>
internal sealed class Core : IDisposable
{
    private readonly IHost _host;
    private readonly ConcurrentQueue<Received> _received = new();
    private readonly ConcurrentQueue<TelegramGatewayStatusReported> _statuses = new();

    private Core(string core, string bridge)
    {
        var builder = Host.CreateEmptyApplicationBuilder(null);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:RabbitMq"] = core,
            [TelegramBridgeSettings.ConnectionKey] = bridge,
        });
        builder.Services.AddTelegramBridge(builder.Configuration);
        builder.Services.AddPlatformMessaging(builder.Configuration, bus =>
        {
            bus.AddTelegramBridge(builder.Configuration);
            bus.AddConsumer<TelegramProbeConsumer>().Endpoint(e => e.InstanceId = Guid.NewGuid().ToString("N"));
        });
        builder.Services.AddSingleton(this);
        _host = builder.Build();
    }

    public IReadOnlyList<Received> Received => [.. _received];

    public IReadOnlyList<int> Posts => [.. _received.Select(r => r.MessageId).OfType<int>()];

    public IReadOnlyList<TelegramGatewayStatusReported> Statuses => [.. _statuses];

    public IServiceProvider Services => _host.Services;

    public static async Task<Core> StartAsync(string core, string bridge)
    {
        var started = new Core(core, bridge);
        await started._host.StartAsync(TestContext.Current.CancellationToken);
        return started;
    }

    public async Task UseGatewayAsync(Func<ITelegramGateway, Task> use)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        await use(scope.ServiceProvider.GetRequiredService<ITelegramGateway>());
    }

    public void Dispose()
    {
        _host.StopAsync().GetAwaiter().GetResult();
        _host.Dispose();
    }

    private sealed class TelegramProbeConsumer(Core core)
        : IConsumer<TelegramMessageReceived>, IConsumer<TelegramAccessChanged>, IConsumer<TelegramGatewayStatusReported>
    {
        public Task Consume(ConsumeContext<TelegramMessageReceived> context) =>
            Add(new Received(context.MessageId, context.Message.MessageId));

        public Task Consume(ConsumeContext<TelegramAccessChanged> context) => Add(new Received(context.MessageId, null));

        public Task Consume(ConsumeContext<TelegramGatewayStatusReported> context)
        {
            core._statuses.Enqueue(context.Message);
            return Task.CompletedTask;
        }

        private Task Add(Received received)
        {
            core._received.Enqueue(received);
            return Task.CompletedTask;
        }
    }
}
