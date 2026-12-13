using MassTransit;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Analytics;
using Platform.Caching;
using Platform.Http;
using Platform.Http.RateLimiting;
using Platform.Messaging;
using Platform.Modules.Posts.Contracts;
using Platform.Persistence;

namespace Platform.Modules.Posts;

/// <summary>
/// The Posts module in the API host (ADR-0029): the post API, the fresh feed (ADR-0043) with its cache (ADR-0080) and its database. It needs the Editor module
/// (<c>IBlockDocumentValidator</c>) and the Blogs module (<c>IBlogDirectory</c>) registered in the same host, and
/// offers other modules <see cref="IPostDirectory"/> (ADR-0048).
/// </summary>
public static class PostsModule
{
    /// <summary>The platform database, as in the migrator (ADR-0004).</summary>
    public const string ConnectionStringName = "Platform";

    public static WebApplicationBuilder AddPostsModule(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddModuleDbContext<PostsDbContext>(
            builder.Configuration.GetConnectionString(ConnectionStringName)!);
        builder.Services.AddScoped<IPostDirectory, PostDirectory>();
        builder.Services.AddScoped<IPublicationStats, PublicationStats>();
        builder.Services.AddScoped<ITopicActivity, TopicActivity>();
        builder.Services.AddScoped<IAuthorPosts, AuthorPosts>();
        builder.Services.AddScoped<IPostModeration, PostModeration>();
        builder.Services.AddScoped<IPostSearchSource, PostSearchSource>();
        builder.Services.AddApiEndpoints<PostEndpoints>();
        builder.Services.AddApiEndpoints<PostVersionEndpoints>();
        builder.Services.AddRateLimitPolicy(CoAuthorEndpoints.Policy, CoAuthorEndpoints.PolicyDefaults);
        builder.Services.AddApiEndpoints<CoAuthorEndpoints>();
        builder.Services.AddApiEndpoints<Telegram.TelegramImportEndpoints>();
        // The edits of channels' posts offered to their authors (E19-11, ADR-0254).
        builder.Services.AddScoped<Telegram.TelegramEditOffers>();
        builder.Services.AddApiEndpoints<Telegram.TelegramEditEndpoints>();
        builder.Services.AddApiEndpoints<Telegram.TelegramAnnouncementEndpoints>();
        // The fallback import from a Telegram Desktop export (E19-08, ADR-0253).
        builder.Services.TryAddSingleton(Telegram.TelegramArchiveLimits.Default);
        builder.Services.AddScoped<Telegram.TelegramArchives>();
        builder.Services.AddPlatformCache(builder.Configuration);
        builder.Services.AddScoped<FeedPageCache>();
        builder.Services.AddScoped<IFeedExclusionSource, GuestExclusions>();
        builder.Services.AddApiEndpoints<FreshFeedEndpoints>();
        builder.Services.AddApiEndpoints<EditorialFeedEndpoints>();
        builder.Services.AddApiEndpoints<BlogFeedEndpoints>();
        builder.Services.AddApiEndpoints<PostSitemapEndpoints>();
        builder.Services.AddApiEndpoints<TagFeedEndpoints>();
        builder.Services.AddRateLimitPolicy(TagSuggestionEndpoints.Policy, TagSuggestionEndpoints.PolicyDefaults);
        builder.Services.AddApiEndpoints<TagSuggestionEndpoints>();
        builder.Services.AddSingleton<ViewSaltCache>();
        builder.Services.AddScoped<IViewCounter, BufferedViewCounter>();
        // The flush hands the counted views to the analytics database (E16-18, ADR-0234).
        builder.Services.AddAnalyticsEvents(builder.Configuration);
        builder.Services.AddSingleton<ViewFlusher>();
        builder.Services.AddHostedService<ViewFlushService>();
        builder.Services.AddApiEndpoints<PostViewEndpoints>();
        // The statistics of a post read the analytics database (E16-19, ADR-0251).
        builder.Services.AddAnalyticsReader(builder.Configuration);
        builder.Services.AddApiEndpoints<PostStatsEndpoints>();
        builder.Services.AddApiEndpoints<BlogStatsEndpoints>();
        builder.Services.AddScoped<ViewedHistory>();
        builder.Services.AddHostedService<ViewedHistoryPurgeService>();
        builder.Services.AddApiEndpoints<ViewedFeedEndpoints>();
        builder.Services.AddScoped<HotnessCalculator>();
        builder.Services.AddHostedService<HotnessService>();
        builder.Services.AddApiEndpoints<PopularFeedEndpoints>();
        builder.Services.AddApiEndpoints<TopFeedEndpoints>();
        builder.Services.AddApiEndpoints<BlogRatingEndpoints>();
        builder.Services.AddScoped<InterestingBlogsCache>();
        builder.Services.AddApiEndpoints<InterestingBlogEndpoints>();
        builder.Services.AddApiEndpoints<MyFeedEndpoints>();
        builder.Services.AddApiEndpoints<BookmarkFeedEndpoints>();
        builder.Services.AddApiEndpoints<RepostEndpoints>();
        builder.Services.AddApiEndpoints<PostReplyEndpoints>();
        builder.Services.AddApiEndpoints<PostRecommendationEndpoints>();
        builder.Services.AddApiEndpoints<RecommendedPostEndpoints>();
        builder.Services.AddApiEndpoints<PinEndpoints>();
        builder.Services.AddApiEndpoints<DraftListEndpoints>();
        // The automatic summaries of long posts and the authors' switch (E17-11, ADR-0271); the workers write them.
        builder.Services.AddApiEndpoints<PostSummaryEndpoints>();
        // The readings of long posts aloud and the authors' switch (E17-12, ADR-0272); the workers make them.
        builder.Services.AddApiEndpoints<PostAudioEndpoints>();
        return builder;
    }

    /// <summary>
    /// The module's outbox in the API host (ADR-0005): publishing, editing and deleting a post publish
    /// <see cref="PostChanged"/> through <c>IModuleOutbox&lt;PostsDbContext&gt;</c> (ADR-0094).
    /// </summary>
    public static IBusRegistrationConfigurator AddPostsOutbox(this IBusRegistrationConfigurator bus)
    {
        ArgumentNullException.ThrowIfNull(bus);
        return bus.AddModuleOutbox<PostsDbContext>();
    }

    /// <summary>
    /// What the workers host needs of the module: its database, <see cref="IPostSearchSource"/>, which the Search
    /// module reads (ADR-0094), the feed cache its consumer drops and the passes of the rating of blogs (ADR-0206); the
    /// consumers come from <see cref="AddPostsConsumers"/>.
    /// </summary>
    public static IServiceCollection AddPostsWorkers(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleDbContext<PostsDbContext>(configuration.GetConnectionString(ConnectionStringName)!);
        services.AddScoped<IPostSearchSource, PostSearchSource>();
        // The notification mails and the digest (E12-07, ADR-0213).
        services.AddScoped<IPostDirectory, PostDirectory>();
        services.AddScoped<IPostDigest, PostDigest>();
        services.AddScoped<FeedPageCache>();
        services.AddScoped<Media.Contracts.IMediaReferences, PostMediaReferences>();
        services.AddScoped<BlogRatingCalculator>();
        services.AddHostedService<BlogRatingService>();
        // The imports of channels' histories (E19-07, ADR-0241).
        services.AddScoped<Telegram.TelegramImports>();
        // The relay of channels' new posts (E19-09, ADR-0242).
        services.AddScoped<Telegram.TelegramRelays>();
        // The edits of channels' posts (E19-11, ADR-0254).
        services.AddScoped<Telegram.TelegramEditOffers>();
        services.AddScoped<Telegram.TelegramEdits>();
        // The announcements of posts in the authors' channels (E19-19, ADR-0257).
        services.AddSingleton(Telegram.TelegramAnnouncementSite.Read(configuration));
        services.AddScoped<Telegram.TelegramAnnouncements>();
        // The automatic summaries of long posts (E17-11, ADR-0271): the provider behind ISummaryProvider.
        var summaries = PostSummarySettings.Read(configuration);
        services.AddSingleton(summaries);
        services.TryAddSingleton<ISummaryProvider, FakeSummaryProvider>();
        services.AddScoped<PostSummaries>();
        services.AddHostedService<PostSummaryService>();
        // The readings of long posts aloud (E17-12, ADR-0272): the provider behind ISpeechProvider, the files in Media.
        services.AddSingleton(PostAudioSettings.Read(configuration));
        services.TryAddSingleton<ISpeechProvider, FakeSpeechProvider>();
        services.AddScoped<PostAudios>();
        services.AddHostedService<PostAudioService>();
        services.AddModuleConsumerOutbox<PostsDbContext>();
        services.AddHostedService<Telegram.TelegramImportService>();
        // The events of views the workers deliver to the analytics database (E16-18, ADR-0234).
        services.AddSingleton(ViewEvents.Stream);
        return services;
    }

    /// <summary>
    /// The module's consumers with the inbox in its schema (ADR-0005), in the workers host: the posts of a merged topic
    /// move with it (E15-12, ADR-0176).
    /// </summary>
    public static IBusRegistrationConfigurator AddPostsConsumers(this IBusRegistrationConfigurator bus)
    {
        ArgumentNullException.ThrowIfNull(bus);
        bus.AddConsumer<TopicMergedPostsConsumer, TopicMergedPostsConsumerDefinition>();
        bus.AddConsumer<PostsAccountDeletedConsumer, PostsAccountDeletedConsumerDefinition>();
        bus.AddConsumer<Telegram.TelegramHistoryConsumer, Telegram.TelegramHistoryConsumerDefinition>();
        bus.AddConsumer<Telegram.TelegramImportCopyConsumer, Telegram.TelegramImportCopyConsumerDefinition>();
        bus.AddConsumer<Telegram.TelegramRelayConsumer, Telegram.TelegramRelayConsumerDefinition>();
        bus.AddConsumer<Telegram.ChannelUnlinkedPostsConsumer, Telegram.ChannelUnlinkedPostsConsumerDefinition>();
        bus.AddConsumer<Telegram.TelegramAnnouncementConsumer, Telegram.TelegramAnnouncementConsumerDefinition>();
        bus.AddConsumer<PostSummaryConsumer, PostSummaryConsumerDefinition>();
        bus.AddConsumer<PostAudioConsumer, PostAudioConsumerDefinition>();
        bus.AddEntityFrameworkOutbox<PostsDbContext>(outbox =>
        {
            outbox.UseModulePostgres();
            outbox.DuplicateDetectionWindow = TimeSpan.FromDays(1);
        });
        return bus;
    }
}
