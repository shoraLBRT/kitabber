using MassTransit;
using Platform.Configuration;
using Platform.Messaging;
using Platform.Observability;
using Platform.Telegram.Bridge;
using Platform.Telegram.Contracts;
using Platform.Telegram.Gateway.Announcements;
using Platform.Telegram.Gateway.BotApi;
using Platform.Telegram.Gateway.Fake;
using Platform.Telegram.Gateway.Files;
using Platform.Telegram.Gateway.History;
using Platform.Telegram.Gateway.Limits;

namespace Platform.Telegram.Gateway;

/// <summary>Composition of the gateway (ADR-0236): one source of updates, the poller and the queues to the core.</summary>
public static class GatewayHost
{
    /// <summary>The service name in traces, metrics and logs (ADR-0015).</summary>
    public const string ServiceName = "platform-telegram-gateway";

    /// <summary>The settings the host checks at start (ADR-0007); each one is described in docs/CONFIG.md.</summary>
    public static IReadOnlyList<Setting> Settings { get; } =
        [.. GatewaySettings.All, .. TelegramBridgeSettings.Gateway, .. ObservabilitySettings.All];

    public static HostApplicationBuilder CreateBuilder(string[] args)
    {
        var builder = Host.CreateApplicationBuilder(args);
        builder.ConfigurePlatform(Settings);
        builder.AddPlatformObservability(ServiceName);
        builder.ConfigureContainer(new DefaultServiceProviderFactory(
            new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true }));
        builder.Services.AddSingleton(TimeProvider.System);
        AddSource(builder.Services, builder.Configuration);
        builder.Services.AddSingleton<GatewayState>();
        builder.Services.AddSingleton<IEventSink, QueueEventSink>();
        builder.Services.AddSingleton(new FileCopierOptions(GatewaySettings.ReadFilesFolder(builder.Configuration), TimeSpan.FromSeconds(1)));
        builder.Services.AddSingleton<IFileUploads, HttpFileUploads>();
        builder.Services.AddSingleton<FileCopier>();
        builder.Services.AddSingleton<OwnMessages>();
        builder.Services.AddSingleton<SendLimiter>();
        AddBus(builder.Services, builder.Configuration);
        // After the bus, so it stops before it.
        builder.Services.AddHostedService<UpdatePoller>();
        return builder;
    }

    private static void AddSource(IServiceCollection services, IConfiguration configuration)
    {
        if (GatewaySettings.ReadProvider(configuration) == GatewayProvider.Fake)
        {
            var scenarios = GatewaySettings.ReadScenarios(configuration);
            services.AddSingleton<IUpdateSource>(provider =>
                new FakeUpdateSource(scenarios, provider.GetRequiredService<TimeProvider>()));
            services.AddSingleton<ITelegramFiles, FakeTelegramFiles>();
            services.AddSingleton<IHistorySource, FakeHistorySource>();
            services.AddSingleton<ITelegramAnnouncer, FakeAnnouncer>();
            return;
        }

        var options = GatewaySettings.ReadBotApi(configuration);
        services.AddSingleton<ITelegramFiles>(_ => new BotApiFiles(options));
        services.AddSingleton<ITelegramAnnouncer>(_ => new BotApiAnnouncer(options));
        // MTProto is not set up yet (#647): an import is told that history cannot be read (ADR-0241).
        services.AddSingleton<IHistorySource, UnavailableHistorySource>();
        services.AddSingleton<IUpdateSource>(provider =>
            new BotApiUpdateSource(options, provider.GetRequiredService<TimeProvider>()));
    }

    private static void AddBus(IServiceCollection services, IConfiguration configuration)
    {
        var broker = TelegramBridgeSettings.ReadEndpoint(configuration)!;
        var tls = TelegramBridgeSettings.ReadTls(configuration);

        // The gateway starts without the broker and waits for it: it may stand far away, and the line may be down.
        services.AddOptions<MassTransitHostOptions>().Configure(host =>
        {
            host.WaitUntilStarted = false;
            host.StopTimeout = TimeSpan.FromSeconds(20);
        });
        services.AddMassTransit(bus =>
        {
            bus.AddConsumer<StatusCommandConsumer>();
            bus.AddConsumer<CopyFileConsumer>();
            bus.AddConsumer<ReadHistoryConsumer>();
            bus.AddConsumer<AnnounceConsumer>();
            bus.UsingRabbitMq((context, cfg) =>
            {
                cfg.Host(broker, tls);
                cfg.ReceiveEndpoint(TelegramQueues.Commands, endpoint =>
                {
                    // Only what is sent to the queue by name: the gateway may touch no other exchange of the broker.
                    endpoint.ConfigureConsumeTopology = false;
                    endpoint.PublishFaults = false;
                    endpoint.UseMessageRetry(retry => retry.Intervals(100, 1000, 5000));
                    // Inside the retries: every attempt is counted with its outcome (ADR-0258).
                    endpoint.UseConsumeFilter(typeof(CommandMetricsFilter<>), context);
                    endpoint.ConfigureConsumer<StatusCommandConsumer>(context);
                    endpoint.ConfigureConsumer<CopyFileConsumer>(context);
                    endpoint.ConfigureConsumer<ReadHistoryConsumer>(context);
                    endpoint.ConfigureConsumer<AnnounceConsumer>(context);
                });
            });
        });
    }
}
