using MassTransit;
using Platform.Analytics;
using Platform.Caching;
using Platform.Configuration;
using Platform.Mail;
using Platform.Messaging;
using Platform.Modules.Achievements;
using Platform.Modules.Blogs;
using Platform.Modules.Comments;
using Platform.Modules.Editor;
using Platform.Modules.Identity.Email;
using Platform.Modules.Media;
using Platform.Modules.Messages;
using Platform.Modules.Moderation;
using Platform.Modules.Notifications;
using Platform.Modules.Polls;
using Platform.Modules.Posts;
using Platform.Modules.Preferences;
using Platform.Modules.ProductAnalytics;
using Platform.Modules.Reactions;
using Platform.Modules.Search;
using Platform.Observability;
using Platform.Telegram.Bridge;

namespace Platform.Workers;

/// <summary>
/// Composition of the background workers host: the bus with every module's consumers, the cache and the delivery of
/// queued mail (ADR-0017). A module task adds its services to <see cref="CreateBuilder"/> and its consumers and outbox
/// in <see cref="AddModules"/>; tests build the host without modules through <see cref="Configure"/>, with their own
/// consumers.
/// </summary>
public static class WorkerHost
{
    /// <summary>The settings the host checks at start (ADR-0007); each one is described in docs/CONFIG.md.</summary>
    /// <summary>The service name in traces, metrics and logs (ADR-0015).</summary>
    public const string ServiceName = "platform-workers";

    public static IReadOnlyList<Setting> Settings { get; } = [.. MessagingSettings.All, .. CacheSettings.All, .. MailSettings.All, .. AnalyticsSettings.Delivery, .. TelegramBridgeSettings.Core, .. ObservabilitySettings.All, .. BlogsModule.WorkerSettings, .. SearchModule.Settings, .. MediaSettings.Worker, .. PostsSettings.Worker, .. AntispamSettings.All, .. Platform.Modules.Notifications.Push.WebPushSettings.All, .. Platform.Modules.Notifications.Mails.NotificationMailSettings.Workers];

    public static HostApplicationBuilder CreateBuilder(string[] args, Action<IBusRegistrationConfigurator>? configureBus = null)
    {
        var builder = Host.CreateApplicationBuilder(args);
        builder.ConfigurePlatform(Settings);
        builder.AddPlatformObservability(ServiceName);
        builder.Services.AddIdentityWorkers(builder.Configuration);
        builder.Services.AddBlogsWorkers(builder.Configuration);
        builder.Services.AddPreferencesWorkers(builder.Configuration);
        builder.Services.AddNotificationsWorkers(builder.Configuration);
        builder.Services.AddPostsWorkers(builder.Configuration);
        builder.Services.AddEditorWorkers();
        builder.Services.AddModerationWorkers(builder.Configuration);
        builder.Services.AddPollsWorkers(builder.Configuration);
        builder.Services.AddAchievementsWorkers(builder.Configuration);
        builder.Services.AddSearchWorkers(builder.Configuration);
        builder.Services.AddMediaWorkers(builder.Configuration);
        builder.Services.AddCommentsWorkers(builder.Configuration);
        builder.Services.AddReactionsWorkers(builder.Configuration);
        builder.Services.AddMessagesWorkers(builder.Configuration);
        builder.Services.AddProductAnalyticsWorkers();
        // The streams are registered by the modules above (ADR-0234).
        builder.Services.AddAnalyticsDelivery(builder.Configuration);
        // The only way between the core and the Telegram gateway; off without its broker (ADR-0236).
        builder.Services.AddTelegramBridge(builder.Configuration);
        // The modules give the gateway commands also while the bridge is off; then nobody takes them.
        builder.Services.AddTelegramGateway();
        Configure(builder.Services, builder.Configuration, bus =>
        {
            AddModules(bus);
            bus.AddTelegramBridge(builder.Configuration);
            configureBus?.Invoke(bus);
        });
        return builder;
    }

    public static void Configure(
        IServiceCollection services,
        IConfiguration configuration,
        Action<IBusRegistrationConfigurator>? configureBus = null)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddPlatformCache(configuration);
        services.AddPlatformMailDelivery(configuration);
        services.AddPlatformMessaging(configuration, bus =>
        {
            bus.AddMailDelivery();
            configureBus?.Invoke(bus);
        });
    }

    // One line per module: its consumers and, when it publishes, its outbox (AddModuleOutbox, ADR-0005).
    private static void AddModules(IBusRegistrationConfigurator bus) =>
        bus.AddIdentityConsumers().AddBlogsConsumers().AddPostsConsumers().AddModerationConsumers().AddPreferencesConsumers().AddPollsConsumers().AddNotificationsConsumers().AddSearchConsumers()
            .AddMediaConsumers().AddCommentsConsumers().AddReactionsConsumers().AddAchievementsConsumers();
}
