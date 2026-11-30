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
/// the outbox of <see cref="PostSanctioned"/> and <see cref="PostSanctionLifted"/>. It has no consumers.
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
        builder.Services.AddScoped<IFeedExclusionSource, ModerationFeedExclusions>();
        builder.Services.AddApiEndpoints<ModerationEndpoints>();
        return builder;
    }

    /// <summary>The module's outbox in the API host (ADR-0005): the sanction events leave with the sanction.</summary>
    public static IBusRegistrationConfigurator AddModerationOutbox(this IBusRegistrationConfigurator bus)
    {
        ArgumentNullException.ThrowIfNull(bus);
        return bus.AddModuleOutbox<ModerationDbContext>();
    }
}

/// <summary>
/// What every feed leaves out by moderation (E15-04, ADR-0089, ADR-0169): the posts with a <c>feed_exclusion</c> that
/// holds, for every reader and every guest. They stay reachable by their link.
/// </summary>
internal sealed class ModerationFeedExclusions(ModerationDbContext db) : IFeedExclusionSource
{
    public Task<FeedExclusions> ForReaderAsync(Guid accountId, CancellationToken cancellationToken) =>
        ExcludedAsync(cancellationToken);

    public Task<FeedExclusions> ForGuestAsync(CancellationToken cancellationToken) => ExcludedAsync(cancellationToken);

    private async Task<FeedExclusions> ExcludedAsync(CancellationToken ct)
    {
        var posts = await db.Sanctions.AsNoTracking()
            .Where(s => s.Kind == SanctionKinds.FeedExclusion && s.LiftedAt == null)
            .Select(s => s.PostId)
            .ToListAsync(ct);
        return posts.Count == 0 ? FeedExclusions.None : new FeedExclusions(posts, [], []);
    }
}
