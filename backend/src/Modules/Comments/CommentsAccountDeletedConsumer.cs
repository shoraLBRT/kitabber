using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Messaging;
using Platform.Modules.Identity.Contracts;
using Platform.Persistence;

namespace Platform.Modules.Comments;

/// <summary>
/// Erases what the Comments module keeps of a deleted account (FR-ID-5, E03-11, ADR-0180): its visits to the comments
/// of posts always; its comments as the owner chose. With <see cref="AccountContentFates.Delete"/> each comment becomes
/// the stub of its replies (<see cref="Comment.Delete"/>, its text and attachments gone, the replies of others stay);
/// with <see cref="AccountContentFates.Anonymize"/> the comments stay without the author's profile (the Blogs module
/// erases it). The changes and the inbox record are saved together after it returns
/// (<see cref="CommentsAccountDeletedConsumerDefinition"/>); a repeat finds nothing left.
/// </summary>
public sealed class CommentsAccountDeletedConsumer(CommentsDbContext db, TimeProvider time) : IConsumer<AccountDeleted>
{
    public async Task Consume(ConsumeContext<AccountDeleted> context)
    {
        var account = context.Message.AccountId;
        var ct = context.CancellationToken;
        db.Visits.RemoveRange(await db.Visits.Where(v => v.AccountId == account).ToListAsync(ct));
        if (context.Message.Content != AccountContentFates.Delete)
        {
            return;
        }

        var comments = await db.Comments.IgnoreQueryFilters()
            // One a moderator deleted keeps its text for the undo (ADR-0225): it goes with the account too.
            .Where(c => c.AuthorAccountId == account && (c.DeletedAt == null || c.ModeratedAt != null))
            .ToListAsync(ct);
        var now = time.GetUtcNow();
        foreach (var comment in comments)
        {
            comment.Delete(now);
        }

        var ids = comments.Select(c => c.Id).ToList();
        db.Attachments.RemoveRange(await db.Attachments.Where(a => ids.Contains(a.CommentId)).ToListAsync(ct));
    }
}

/// <summary>The inbox of the Comments schema for <see cref="CommentsAccountDeletedConsumer"/> (ADR-0005).</summary>
public sealed class CommentsAccountDeletedConsumerDefinition
    : ModuleConsumerDefinition<CommentsAccountDeletedConsumer, CommentsDbContext>;

/// <summary>What the workers host needs of the Comments module: its database and its consumers (ADR-0005).</summary>
public static class CommentsWorkers
{
    /// <summary>The module's database in the workers host; its consumers come from <see cref="AddCommentsConsumers"/>.</summary>
    public static IServiceCollection AddCommentsWorkers(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleDbContext<CommentsDbContext>(
            configuration.GetConnectionString(CommentsModule.ConnectionStringName)!);
        services.AddScoped<Media.Contracts.IMediaReferences, CommentMediaReferences>();
        services.AddScoped<Comments.Contracts.IShownComments, ShownComments>();
        // The guest comments from the discussion groups of linked channels (E19-13, ADR-0245).
        services.TryAddSingleton(CommentsSettings.ReadLimits(configuration));
        services.AddScoped<GuestComments>();
        services.AddScoped<GuestCommentHistory>();
        return services;
    }

    /// <summary>
    /// The module's consumers with the inbox in its schema (ADR-0005): the erasure of a deleted account and the guest
    /// comments from Telegram.
    /// </summary>
    public static IBusRegistrationConfigurator AddCommentsConsumers(this IBusRegistrationConfigurator bus)
    {
        ArgumentNullException.ThrowIfNull(bus);
        bus.AddConsumer<CommentsAccountDeletedConsumer, CommentsAccountDeletedConsumerDefinition>();
        bus.AddConsumer<GuestCommentConsumer, GuestCommentConsumerDefinition>();
        bus.AddConsumer<GuestCommentHistoryConsumer, GuestCommentHistoryConsumerDefinition>();
        bus.AddConsumer<ChannelUnlinkedCommentsConsumer, ChannelUnlinkedCommentsConsumerDefinition>();
        bus.AddEntityFrameworkOutbox<CommentsDbContext>(outbox =>
        {
            outbox.UseModulePostgres();
            outbox.DuplicateDetectionWindow = TimeSpan.FromDays(1);
        });
        return bus;
    }
}
