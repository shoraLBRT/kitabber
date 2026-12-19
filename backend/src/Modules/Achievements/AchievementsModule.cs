using MassTransit;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Platform.Http;
using Platform.Messaging;
using Platform.Persistence;

namespace Platform.Modules.Achievements;

/// <summary>
/// The Achievements module (E16-14, ADR-0260). In the API host: the showcase of a profile, the
/// administration of the rules and the database. In the workers host: the consumers of the other modules' events that count contributions and give the achievements, and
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
        builder.Services.AddApiEndpoints<AdminAchievementEndpoints>();
        return builder;
    }

    /// <summary>
    /// The module's outbox in the API host (ADR-0005): an edit of a rule publishes <c>AchievementRuleEdited</c> through
    /// <c>IModuleOutbox&lt;AchievementsDbContext&gt;</c> for the moderators' journal (ADR-0189).
    /// </summary>
    public static IBusRegistrationConfigurator AddAchievementsOutbox(this IBusRegistrationConfigurator bus)
    {
        ArgumentNullException.ThrowIfNull(bus);
        return bus.AddModuleOutbox<AchievementsDbContext>();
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

    /// <summary>
    /// The module's consumers with the inbox and the outbox in its schema (ADR-0005): an award leaves as
    /// <c>AchievementAwarded</c> with its commit, for the notification.
    /// </summary>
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
