using MassTransit;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Platform.Http;
using Platform.Messaging;
using Platform.Modules.Moderation.Contracts;
using Platform.Modules.Posts.Contracts;
using Platform.Persistence;

namespace Platform.Modules.Moderation;

/// <summary>
/// The Moderation module in the API host (E15-04, ADR-0169): the sanctions of posts and their API, the journal of the
/// moderators' actions, the posts removed from the feeds for the Posts module (<see cref="IFeedExclusionSource"/>) and
/// the outbox of <see cref="PostSanctioned"/> and <see cref="PostSanctionLifted"/>. In the workers host its consumer
/// journals the administrators' actions on topics (<see cref="TopicJournalConsumer"/>), the marks of authenticity of
/// blogs (<see cref="BlogVerificationJournalConsumer"/>) and the threads of comments the
/// posts' authors deleted (<see cref="CommentThreadJournalConsumer"/>).
/// </summary>
public static class ModerationModule
{
    /// <summary>The platform database, as in the migrator (ADR-0004).</summary>
    public const string ConnectionStringName = "Platform";

    public static WebApplicationBuilder AddModerationModule(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddModuleDbContext<ModerationDbContext>(
            builder.Configuration.GetConnectionString(ConnectionStringName)!);
        builder.Services.AddScoped<PostSanctions>();
        builder.Services.AddScoped<CommentSanctions>();
        builder.Services.AddScoped<TopicAccess>();
        builder.Services.AddScoped<AccountBans>();
        builder.Services.AddScoped<Appeals>();
        builder.Services.AddScoped<IAccountRestrictions, AccountRestrictions>();
        builder.Services.AddScoped<IFeedExclusionSource, ModerationFeedExclusions>();
        builder.Services.AddScoped<IHeldContent, HeldContent>();
        builder.Services.AddScoped<ILegalBlocks, LegalBlocks>();
        builder.Services.AddSingleton(AntispamSettings.ReadLimits(builder.Configuration));
        builder.Services.AddScoped<AntispamLists>();
        builder.Services.AddScoped<ISpamCheck, SpamCheck>();
        builder.Services.AddScoped<IMessageSpam, MessageSpam>();
        builder.Services.AddScoped<AntispamReview>();
        builder.Services.AddApiEndpoints<ModerationEndpoints>();
        builder.Services.AddApiEndpoints<AdminAccountEndpoints>();
        builder.Services.AddApiEndpoints<AppealEndpoints>();
        builder.Services.AddApiEndpoints<CommentSanctionEndpoints>();
        builder.Services.AddScoped<PlatformMetrics>();
        builder.Services.AddApiEndpoints<PlatformMetricsEndpoints>();
        return builder;
    }

    /// <summary>
    /// The check of the bans before every write an endpoint marks (E15-05, ADR-0171). It goes after
    /// <c>UsePlatformApi</c>, so it runs after authentication and authorization and before the endpoint.
    /// </summary>
    public static WebApplication UseAccountRestrictions(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.UseMiddleware<AccountRestrictionMiddleware>();
        return app;
    }

    /// <summary>
    /// What the workers host needs of the module: its database and the posts kept out of the feeds, which the rating of
    /// blogs does not count (#589, ADR-0206); the consumers come from <see cref="AddModerationConsumers"/>.
    /// </summary>
    public static IServiceCollection AddModerationWorkers(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleDbContext<ModerationDbContext>(configuration.GetConnectionString(ConnectionStringName)!);
        services.AddScoped<IFeedExclusionSource, ModerationFeedExclusions>();
        // A notification mail names no post readers may not open (E12-07, ADR-0213).
        services.AddScoped<IHeldContent, HeldContent>();
        // The directory of the Posts module leaves out the posts blocked by law (#563, ADR-0191).
        services.AddScoped<ILegalBlocks, LegalBlocks>();
        // A new post of a channel relayed by itself passes the bans and the antispam as any publication (ADR-0242).
        services.AddScoped<IAccountRestrictions, AccountRestrictions>();
        services.AddSingleton(AntispamSettings.ReadLimits(configuration));
        services.AddScoped<AntispamLists>();
        services.AddScoped<ISpamCheck, SpamCheck>();
        return services;
    }

    /// <summary>
    /// The module's consumers with the inbox in its schema (ADR-0005), in the workers host: the administrators' actions
    /// on topics go into the journal (E15-12, ADR-0176).
    /// </summary>
    public static IBusRegistrationConfigurator AddModerationConsumers(this IBusRegistrationConfigurator bus)
    {
        ArgumentNullException.ThrowIfNull(bus);
        bus.AddConsumer<TopicJournalConsumer, TopicJournalConsumerDefinition>();
        bus.AddConsumer<BlogVerificationJournalConsumer, BlogVerificationJournalConsumerDefinition>();
        bus.AddConsumer<CommentThreadJournalConsumer, CommentThreadJournalConsumerDefinition>();
        bus.AddConsumer<ReactionSetJournalConsumer, ReactionSetJournalConsumerDefinition>();
        bus.AddConsumer<TopicStopWordJournalConsumer, TopicStopWordJournalConsumerDefinition>();
        bus.AddConsumer<AchievementRuleJournalConsumer, AchievementRuleJournalConsumerDefinition>();
        bus.AddConsumer<ImageReviewConsumer, ImageReviewConsumerDefinition>();
        bus.AddEntityFrameworkOutbox<ModerationDbContext>(outbox =>
        {
            outbox.UseModulePostgres();
            outbox.DuplicateDetectionWindow = TimeSpan.FromDays(1);
        });
        return bus;
    }

    /// <summary>The module's outbox in the API host (ADR-0005): the sanction events leave with the sanction.</summary>
    public static IBusRegistrationConfigurator AddModerationOutbox(this IBusRegistrationConfigurator bus)
    {
        ArgumentNullException.ThrowIfNull(bus);
        return bus.AddModuleOutbox<ModerationDbContext>();
    }
}

/// <summary>
/// What every feed leaves out by moderation (E15-04, ADR-0089, ADR-0169): the posts with a <c>feed_exclusion</c> or a
/// <c>legal_block</c> (ADR-0191) that holds and the posts waiting in the review queue of the antispam (E15-08,
/// ADR-0172), for every reader and every guest. All but the blocked ones stay reachable by their link;
/// the blocked ones are <see cref="FeedExclusions.Unavailable"/> too, so a card that embeds one hides it (#563).
/// </summary>
internal sealed class ModerationFeedExclusions(ModerationDbContext db) : IFeedExclusionSource
{
    public Task<FeedExclusions> ForReaderAsync(Guid accountId, CancellationToken cancellationToken) =>
        ExcludedAsync(cancellationToken);

    public Task<FeedExclusions> ForGuestAsync(CancellationToken cancellationToken) => ExcludedAsync(cancellationToken);

    private async Task<FeedExclusions> ExcludedAsync(CancellationToken ct)
    {
        var posts = await db.Sanctions.AsNoTracking()
            .Where(s => (s.Kind == SanctionKinds.FeedExclusion || s.Kind == SanctionKinds.LegalBlock) && s.LiftedAt == null)
            .Select(s => new { s.PostId, Blocked = s.Kind == SanctionKinds.LegalBlock })
            .Union(db.ReviewItems.AsNoTracking()
                .Where(i => i.ContentKind == SpamContentKinds.Post && i.Status == ReviewStatuses.Pending && i.Held)
                .Select(i => new { PostId = i.ContentId, Blocked = false }))
            .ToListAsync(ct);
        return posts.Count == 0
            ? FeedExclusions.None
            : new FeedExclusions([.. posts.Select(p => p.PostId).Distinct()], [], [])
            {
                Unavailable = [.. posts.Where(p => p.Blocked).Select(p => p.PostId)],
            };
    }
}

/// <summary>
/// The posts the antispam holds for a moderator (E15-23, ADR-0179): the pending items of the review queue that hide
/// their content, not those only flagged (#540, ADR-0181).
/// </summary>
internal sealed class HeldContent(ModerationDbContext db) : IHeldContent
{
    // A post blocked on a request of an authority (ADR-0191) leaves the search as a held one does.
    public async Task<IReadOnlyCollection<Guid>> HeldPostsAsync(CancellationToken cancellationToken) =>
        await db.ReviewItems.AsNoTracking()
            .Where(i => i.ContentKind == SpamContentKinds.Post && i.Status == ReviewStatuses.Pending && i.Held)
            .Select(i => i.ContentId)
            .Union(db.Sanctions.AsNoTracking()
                .Where(s => s.Kind == SanctionKinds.LegalBlock && s.LiftedAt == null)
                .Select(s => s.PostId))
            .ToListAsync(cancellationToken);

    public async Task<PostHold> PostHoldAsync(Guid postId, CancellationToken cancellationToken)
    {
        var reasons = await db.ReviewItems.AsNoTracking()
            .Where(i => i.ContentKind == SpamContentKinds.Post
                && i.ContentId == postId
                && i.Status == ReviewStatuses.Pending
                && i.Held)
            .Select(i => i.Reasons)
            .FirstOrDefaultAsync(cancellationToken);
        return reasons is null ? PostHold.None
            : reasons.Contains(SpamCheckRequest.PremoderationReason) ? PostHold.Premoderated
            : PostHold.Held;
    }
}

/// <summary>The posts blocked on a request of an authority (E15-07, ADR-0191): the legal blocks that hold.</summary>
internal sealed class LegalBlocks(ModerationDbContext db) : ILegalBlocks
{
    public async Task<LegalBlockNotice?> FindAsync(Guid postId, CancellationToken cancellationToken) =>
        await db.Sanctions.AsNoTracking()
            .Where(s => s.PostId == postId && s.Kind == SanctionKinds.LegalBlock && s.LiftedAt == null)
            .Select(s => new LegalBlockNotice(s.Authority ?? string.Empty, s.AppliedAt))
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlySet<Guid>> AmongAsync(
        IReadOnlyCollection<Guid> postIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(postIds);
        return postIds.Count == 0
            ? new HashSet<Guid>()
            : (await db.Sanctions.AsNoTracking()
                .Where(s => postIds.Contains(s.PostId) && s.Kind == SanctionKinds.LegalBlock && s.LiftedAt == null)
                .Select(s => s.PostId)
                .ToListAsync(cancellationToken))
            .ToHashSet();
    }
}
