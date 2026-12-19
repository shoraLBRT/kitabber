using MassTransit;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Platform.Http;
using Platform.Http.Outbound;
using Platform.Messaging;
using Platform.Modules.Notifications.Mails;
using Platform.Modules.Notifications.Push;
using Platform.Modules.Notifications.Settings;
using Platform.Modules.Notifications.Threads;
using Platform.Persistence;
using Platform.Realtime;

namespace Platform.Modules.Notifications;

/// <summary>
/// The Notifications module in the workers host (ADR-0092): its consumers turn the events of Comments, Reactions and
/// Blogs into notifications and keep them in the schema <c>notifications</c>. In the API host it gives the feed and the
/// counter of the unread ones (E12-02, ADR-0093) and tells the reader's open pages that it changed (E12-04, ADR-0123);
/// browser push goes to the browsers the person subscribed (E12-06, ADR-0200); the person
/// chooses the events of each channel (E12-05, ADR-0212); what they did not
/// read comes by mail, with a weekly digest for who asked for it (E12-07, ADR-0213);
/// they unsubscribe from a thread, and from the letters by a link in them (E12-08, ADR-0214).
/// </summary>
public static class NotificationsModule
{
    /// <summary>The platform database, as in the migrator (ADR-0004).</summary>
    public const string ConnectionStringName = "Platform";

    /// <summary>The module's database and its read endpoints in the API host (E12-02, ADR-0093).</summary>
    public static WebApplicationBuilder AddNotificationsModule(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddModuleDbContext<NotificationsDbContext>(
            builder.Configuration.GetConnectionString(ConnectionStringName)!);
        builder.Services.AddApiEndpoints<NotificationEndpoints>();
        builder.Services.AddApiEndpoints<PushEndpoints>();
        builder.Services.AddApiEndpoints<NotificationSettingsEndpoints>();
        builder.Services.AddApiEndpoints<MutedThreadEndpoints>();
        builder.Services.AddApiEndpoints<UnsubscribeEndpoints>();
        builder.Services.AddSingleton(WebPushSettings.Read(builder.Configuration));
        builder.Services.AddSingleton(NotificationMailSettings.Read(builder.Configuration));
        builder.Services.AddSingleton(UnsubscribeTokens.Read(builder.Configuration));
        return builder;
    }

    /// <summary>
    /// The module's database and services in the workers host; its consumers come from
    /// <see cref="AddNotificationsConsumers"/>. The connection string is the one the Blogs module already checks there.
    /// </summary>
    public static IServiceCollection AddNotificationsWorkers(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleDbContext<NotificationsDbContext>(configuration.GetConnectionString(ConnectionStringName)!);
        services.AddScoped<NotificationWriter>();
        services.AddPlatformRealtimePublisher(configuration);
        services.AddWebPush(configuration);
        services.AddSingleton(NotificationMailSettings.Read(configuration));
        services.AddSingleton(UnsubscribeTokens.Read(configuration));
        services.AddScoped<NotificationLetters>();
        services.AddScoped<InstantMails>();
        services.AddScoped<DigestMails>();
        services.AddSingleton<NotificationMailPass>();
        services.AddHostedService<NotificationMailService>();
        return services;
    }

    /// <summary>
    /// The sender of browser push (ADR-0200): the browsers' push services with the VAPID keys, or the fake — which also
    /// stands while push is off, when the consumer sends nothing.
    /// </summary>
    private static void AddWebPush(this IServiceCollection services, IConfiguration configuration)
    {
        var settings = WebPushSettings.Read(configuration);
        services.AddSingleton(settings);
        if (settings.Provider == WebPushProvider.Vapid)
        {
            services.AddHttpClient<IWebPushSender, VapidWebPushSender>(http => http.Timeout = TimeSpan.FromSeconds(15))
                .ConfigurePrimaryHttpMessageHandler(() => VapidWebPushSender.CreateHandler(new SystemDnsResolver()));
        }
        else
        {
            services.AddSingleton<FakeWebPushSender>();
            services.AddSingleton<IWebPushSender>(sp => sp.GetRequiredService<FakeWebPushSender>());
        }
    }

    /// <summary>
    /// The module's consumers with the inbox in its schema (ADR-0005). A consumer that adds notifications publishes
    /// <see cref="NotificationsArrived"/> through its own outbox, and <see cref="NotificationsArrivedRealtimeConsumer"/>
    /// tells the recipients' pages once that is committed (ADR-0123).
    /// </summary>
    public static IBusRegistrationConfigurator AddNotificationsConsumers(this IBusRegistrationConfigurator bus)
    {
        ArgumentNullException.ThrowIfNull(bus);
        bus.AddConsumer<CommentPostedNotificationsConsumer, CommentPostedNotificationsConsumerDefinition>();
        bus.AddConsumer<CommentMentionsAddedNotificationsConsumer, CommentMentionsAddedNotificationsConsumerDefinition>();
        bus.AddConsumer<CommentThreadDeletedNotificationsConsumer, CommentThreadDeletedNotificationsConsumerDefinition>();
        bus.AddConsumer<ReactionPutNotificationsConsumer, ReactionPutNotificationsConsumerDefinition>();
        bus.AddConsumer<BlogSubscribedNotificationsConsumer, BlogSubscribedNotificationsConsumerDefinition>();
        bus.AddConsumer<PostRepostedNotificationsConsumer, PostRepostedNotificationsConsumerDefinition>();
        bus.AddConsumer<CoAuthorInvitedNotificationsConsumer, CoAuthorInvitedNotificationsConsumerDefinition>();
        bus.AddConsumer<TelegramPostProposedNotificationsConsumer, TelegramPostProposedNotificationsConsumerDefinition>();
        bus.AddConsumer<TelegramPostProposalSettledNotificationsConsumer, TelegramPostProposalSettledNotificationsConsumerDefinition>();
        bus.AddConsumer<TelegramPostEditOfferedNotificationsConsumer, TelegramPostEditOfferedNotificationsConsumerDefinition>();
        bus.AddConsumer<TelegramPostEditSettledNotificationsConsumer, TelegramPostEditSettledNotificationsConsumerDefinition>();
        bus.AddConsumer<AchievementAwardedNotificationsConsumer, AchievementAwardedNotificationsConsumerDefinition>();
        bus.AddConsumer<PostPublishedNotificationsConsumer, PostPublishedNotificationsConsumerDefinition>();
        bus.AddConsumer<PostMentionedNotificationsConsumer, PostMentionedNotificationsConsumerDefinition>();
        bus.AddConsumer<PostRepliedNotificationsConsumer, PostRepliedNotificationsConsumerDefinition>();
        bus.AddConsumer<PostSanctionedNotificationsConsumer, PostSanctionedNotificationsConsumerDefinition>();
        bus.AddConsumer<ContentRejectedNotificationsConsumer, ContentRejectedNotificationsConsumerDefinition>();
        bus.AddConsumer<AppealDecidedNotificationsConsumer, AppealDecidedNotificationsConsumerDefinition>();
        bus.AddConsumer<PostSanctionLiftedNotificationsConsumer, PostSanctionLiftedNotificationsConsumerDefinition>();
        bus.AddConsumer<AccountRestrictedNotificationsConsumer, AccountRestrictedNotificationsConsumerDefinition>();
        bus.AddConsumer<AccountRestrictionLiftedNotificationsConsumer, AccountRestrictionLiftedNotificationsConsumerDefinition>();
        bus.AddConsumer<TopicTransferOfferedNotificationsConsumer, TopicTransferOfferedNotificationsConsumerDefinition>();
        bus.AddConsumer<TopicAdministeredNotificationsConsumer, TopicAdministeredNotificationsConsumerDefinition>();
        bus.AddConsumer<AccountDeletedNotificationsConsumer, AccountDeletedNotificationsConsumerDefinition>();
        bus.AddConsumer<NotificationsArrivedRealtimeConsumer>();
        bus.AddConsumer<NotificationsArrivedPushConsumer>();
        // The letters are written outside a consumer, so the module has its whole outbox in this host (ADR-0213).
        return bus.AddModuleOutbox<NotificationsDbContext>();
    }
}
