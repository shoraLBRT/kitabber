using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Platform.Http;
using Platform.Persistence;

namespace Platform.Modules.FeatureFlags;

/// <summary>The FeatureFlags module in the API host (E01-14, ADR-0125): its database, the reading and the API.</summary>
public static class FeatureFlagsModule
{
    /// <summary>The platform database, as in the migrator (ADR-0004).</summary>
    public const string ConnectionStringName = "Platform";

    public static WebApplicationBuilder AddFeatureFlagsModule(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddFeatureFlags(builder.Configuration.GetConnectionString(ConnectionStringName)!);
        builder.Services.AddApiEndpoints<FeatureFlagEndpoints>();
        return builder;
    }

    /// <summary>The database and <see cref="IFeatureFlags"/>, for the API and for the migrator's command.</summary>
    public static IServiceCollection AddFeatureFlags(this IServiceCollection services, string connectionString)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleDbContext<FeatureFlagsDbContext>(connectionString);
        services.AddScoped<IFeatureFlags>(sp => new DatabaseFeatureFlags(
            sp.GetRequiredService<FeatureFlagsDbContext>(), sp.GetService<TimeProvider>() ?? TimeProvider.System));
        return services;
    }
}
