using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Platform.Caching;

namespace Platform.Analytics;

public static class AnalyticsServiceCollectionExtensions
{
    /// <summary>
    /// <see cref="IAnalyticsEvents"/> for a host whose modules append events (ADR-0234); it needs the platform cache. With
    /// <c>Analytics:Provider</c> off the events go nowhere. A second call (two modules) changes nothing.
    /// </summary>
    public static IServiceCollection AddAnalyticsEvents(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        if (AnalyticsSettings.ReadProvider(configuration) == AnalyticsProvider.Off)
        {
            services.TryAddSingleton<IAnalyticsEvents, NoAnalyticsEvents>();
            return services;
        }

        var maxPending = AnalyticsSettings.ReadMaxPending(configuration);
        services.AddMetrics();
        services.TryAddSingleton<AnalyticsMetrics>();
        services.TryAddSingleton<IAnalyticsEvents>(provider => new BufferedAnalyticsEvents(
            provider.GetRequiredService<IWriteBuffer>(),
            provider.GetRequiredService<AnalyticsMetrics>(),
            maxPending,
            provider.GetRequiredService<ILogger<BufferedAnalyticsEvents>>()));
        return services;
    }

    /// <summary>
    /// <see cref="IAnalyticsReader"/> for a host that shows numbers from the analytics database (ADR-0251): ClickHouse
    /// when <c>Analytics:Provider</c> is ClickHouse and its address is given, otherwise nothing is read. A second call
    /// changes nothing.
    /// </summary>
    public static IServiceCollection AddAnalyticsReader(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        if (AnalyticsSettings.ReadReading(configuration) is { } options)
        {
            services.TryAddSingleton<IAnalyticsReader>(_ => new ClickHouseReader(options));
        }
        else
        {
            services.TryAddSingleton<IAnalyticsReader, NoAnalyticsReader>();
        }

        return services;
    }

    /// <summary>
    /// The delivery of every registered <see cref="AnalyticsStreamDefinition"/> to the database of <c>Analytics:Provider</c>, in the
    /// workers host; nothing when it is off. The host starts and works while the database does not answer, so there is
    /// no readiness check for it.
    /// </summary>
    public static IServiceCollection AddAnalyticsDelivery(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        var provider = AnalyticsSettings.ReadProvider(configuration);
        if (provider == AnalyticsProvider.Off)
        {
            return services;
        }

        if (provider == AnalyticsProvider.InMemory)
        {
            services.AddSingleton<IAnalyticsSink, InMemoryAnalyticsSink>();
        }
        else
        {
            var options = AnalyticsSettings.ReadClickHouse(configuration);
            services.AddSingleton<IAnalyticsSink>(_ => new ClickHouseSink(options));
        }

        var interval = AnalyticsSettings.ReadDeliveryInterval(configuration);
        services.AddMetrics();
        services.TryAddSingleton<AnalyticsMetrics>();
        services.AddSingleton<AnalyticsDelivery>();
        services.AddSingleton<IHostedService>(p => new AnalyticsDeliveryService(
            p.GetRequiredService<AnalyticsDelivery>(), p.GetRequiredService<TimeProvider>(), interval));
        return services;
    }
}
