using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Platform.Analytics;
using Platform.Caching;
using Platform.Http;

namespace Platform.Modules.ProductAnalytics;

/// <summary>
/// The ProductAnalytics module (E17-09, ADR-0268): the steps of the sign-up and publishing funnels go to the analytics
/// database through the shared buffer (ADR-0234), and an admin reads the funnels from it.
/// </summary>
public static class ProductAnalyticsModule
{
    public static WebApplicationBuilder AddProductAnalyticsModule(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddPlatformCache(builder.Configuration);
        builder.Services.AddAnalyticsEvents(builder.Configuration);
        builder.Services.AddAnalyticsReader(builder.Configuration);
        builder.Services.AddApiEndpoints<FunnelEndpoints>();
        return builder;
    }

    /// <summary>The stream of funnel steps the workers deliver to the analytics database.</summary>
    public static IServiceCollection AddProductAnalyticsWorkers(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton(FunnelEvents.Stream);
        return services;
    }
}
