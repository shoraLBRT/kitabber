using MassTransit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Platform.Telegram.Contracts;

namespace Platform.Telegram.Bridge;

public static class TelegramBridgeExtensions
{
    /// <summary>
    /// <see cref="ITelegramGateway"/> for a host whose modules give the gateway commands. A command is published through
    /// the scope's <see cref="IPublishEndpoint"/>: with the host's outbox, or with the outbox of the consumer it is in.
    /// </summary>
    public static IServiceCollection AddTelegramGateway(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddScoped<ITelegramGateway, QueuedTelegramGateway>();
        return services;
    }

    /// <summary>
    /// The relay between the core's bus and the gateway's queues (ADR-0236), in the workers host, together with
    /// <see cref="AddTelegramBridge(IBusRegistrationConfigurator, IConfiguration)"/>. Nothing without
    /// <c>ConnectionStrings:TelegramRabbitMq</c>.
    /// </summary>
    public static IServiceCollection AddTelegramBridge(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (TelegramBridgeSettings.ReadEndpoint(configuration) is not { } broker)
        {
            return services;
        }

        var tls = TelegramBridgeSettings.ReadTls(configuration);
        services.AddTelegramGateway();
        services.AddMetrics();
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<TelegramGatewayWatch>();
        services.AddSingleton(provider => new TelegramBridge(
            provider.GetRequiredService<IBus>(),
            broker,
            tls,
            provider.GetRequiredService<TelegramGatewayWatch>(),
            provider.GetRequiredService<ILogger<TelegramBridge>>()));
        services.AddSingleton<IHostedService>(provider => provider.GetRequiredService<TelegramBridge>());
        // After the bridge, so it stops before it (ADR-0258).
        services.AddHostedService<TelegramGatewayProbe>();
        return services;
    }

    /// <summary>The consumer that passes the commands of the core on to the gateway.</summary>
    public static IBusRegistrationConfigurator AddTelegramBridge(
        this IBusRegistrationConfigurator bus, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(bus);
        if (TelegramBridgeSettings.ReadEndpoint(configuration) is not null)
        {
            bus.AddConsumer<TelegramCommandRelayConsumer>();
        }

        return bus;
    }
}
