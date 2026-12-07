using MassTransit;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Platform.Http;
using Platform.Messaging;
using Platform.Modules.Notifications.Contracts;
using Platform.Modules.Posts.Contracts;
using Platform.Modules.Preferences.Blocks;
using Platform.Modules.Preferences.Contracts;
using Platform.Modules.Preferences.Hidden;
using Platform.Persistence;

namespace Platform.Modules.Preferences;

/// <summary>
/// The Preferences module in the API host (ADR-0070): the settings of a person kept on the server, so that every
/// device applies the same choice, their API and their database. In the workers host it erases the settings of a
/// deleted account (ADR-0087).
/// </summary>
public static class PreferencesModule
{
    /// <summary>The platform database, as in the migrator (ADR-0004).</summary>
    public const string ConnectionStringName = "Platform";

    public static WebApplicationBuilder AddPreferencesModule(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        AddDatabase(builder.Services, builder.Configuration);
        builder.Services.AddApiEndpoints<PreferenceEndpoints>();
        builder.Services.AddApiEndpoints<BlockEndpoints>();
        // The black list for other modules and for the feeds of Posts (ADR-0089, ADR-0091).
        builder.Services.AddScoped<BlockList>();
        builder.Services.AddScoped<IBlockList>(sp => sp.GetRequiredService<BlockList>());
        builder.Services.AddScoped<IFeedExclusionSource>(sp => sp.GetRequiredService<BlockList>());
        // The posts and topics a person hid from the feeds (E11-07, ADR-0119).
        builder.Services.AddApiEndpoints<HiddenEndpoints>();
        builder.Services.AddScoped<IFeedExclusionSource, HiddenFromFeeds>();
        builder.Services.AddScoped<IViewedPostsPreference, ViewedPostsPreference>();
        // «Кто может писать мне» for the Messages module (E13-08, ADR-0204).
        builder.Services.AddScoped<IMessagePrivacy, MessagePrivacy>();
        return builder;
    }

    /// <summary>
    /// The module's database in the workers host; its consumers come from <see cref="AddPreferencesConsumers"/>. The
    /// connection string is the one the Blogs module already checks there.
    /// </summary>
    public static IServiceCollection AddPreferencesWorkers(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        AddDatabase(services, configuration);
        services.AddScoped<INotificationSuppression, BlockedNotificationSuppression>();
        // What the person keeps out of the feeds stays out of the weekly digest too (E12-07, ADR-0213).
        services.AddScoped<IFeedExclusionSource, BlockList>();
        services.AddScoped<IFeedExclusionSource, HiddenFromFeeds>();
        return services;
    }

    /// <summary>The module's consumers with the inbox in its schema (ADR-0005); the module publishes nothing.</summary>
    public static IBusRegistrationConfigurator AddPreferencesConsumers(this IBusRegistrationConfigurator bus)
    {
        ArgumentNullException.ThrowIfNull(bus);
        bus.AddConsumer<AccountDeletedConsumer, AccountDeletedConsumerDefinition>();
        bus.AddEntityFrameworkOutbox<PreferencesDbContext>(outbox =>
        {
            outbox.UseModulePostgres();
            outbox.DuplicateDetectionWindow = TimeSpan.FromDays(1);
        });
        return bus;
    }

    private static void AddDatabase(IServiceCollection services, IConfiguration configuration) =>
        services.AddModuleDbContext<PreferencesDbContext>(configuration.GetConnectionString(ConnectionStringName)!);
}
