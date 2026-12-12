using MassTransit;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Platform.Http;
using Platform.Messaging;
using Platform.Persistence;

namespace Platform.Modules.Achievements;

/// <summary>
/// The Achievements module (E16-14, ADR-0260). In the API host: the showcase of a profile and its database. In the
/// workers host: the consumers of the other modules' events that count contributions and give the achievements, and
/// the erasure of a deleted account (ADR-0087).
/// </summary>
public static class AchievementsModule
{
    /// <summary>The platform database, as in the migrator (ADR-0004).</summary>
    public const string ConnectionStringName = "Platform";

    public static WebApplicationBuilder AddAchievementsModule(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        AddDatabase(builder.Services, builder.Configuration);
        builder.Services.AddApiEndpoints<AchievementEndpoints>();
        return builder;
    }

    /// <summary>The module's database in the workers host; its consumers come from <see cref="AddAchievementsConsumers"/>.</summary>
    public static IServiceCollection AddAchievementsWorkers(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        AddDatabase(services, configuration);
        services.AddScoped<AchievementAwards>();
        return services;
    }

    /// <summary>The module's consumers with the inbox in its schema (ADR-0005); the module publishes nothing.</summary>
    public static IBusRegistrationConfigurator AddAchievementsConsumers(this IBusRegistrationConfigurator bus)
    {
        ArgumentNullException.ThrowIfNull(bus);
        bus.AddConsumer<AchievementsPostPublishedConsumer, AchievementsPostPublishedConsumerDefinition>();
        bus.AddConsumer<AchievementsCommentPostedConsumer, AchievementsCommentPostedConsumerDefinition>();
        bus.AddConsumer<AchievementsBlogSubscribedConsumer, AchievementsBlogSubscribedConsumerDefinition>();
        bus.AddConsumer<AchievementsAccountDeletedConsumer, AchievementsAccountDeletedConsumerDefinition>();
        bus.AddEntityFrameworkOutbox<AchievementsDbContext>(outbox =>
        {
            outbox.UseModulePostgres();
            outbox.DuplicateDetectionWindow = TimeSpan.FromDays(1);
        });
        return bus;
    }

    private static void AddDatabase(IServiceCollection services, IConfiguration configuration) =>
        services.AddModuleDbContext<AchievementsDbContext>(configuration.GetConnectionString(ConnectionStringName)!);
}
