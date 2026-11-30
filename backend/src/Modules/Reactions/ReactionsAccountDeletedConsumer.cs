using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Platform.Messaging;
using Platform.Modules.Identity.Contracts;
using Platform.Persistence;

namespace Platform.Modules.Reactions;

/// <summary>
/// Erases the bookmarks of a deleted account (FR-ID-5, E03-11, ADR-0180): what a person saved is theirs alone. Its
/// reactions stay in the counts of the posts and comments, tied to an account_id nobody can sign in with or find a
/// profile of (ADR-0180). The removal and the inbox record are saved together after it returns
/// (<see cref="ReactionsAccountDeletedConsumerDefinition"/>); a repeat finds nothing.
/// </summary>
public sealed class ReactionsAccountDeletedConsumer(ReactionsDbContext db) : IConsumer<AccountDeleted>
{
    public async Task Consume(ConsumeContext<AccountDeleted> context)
    {
        var account = context.Message.AccountId;
        db.Bookmarks.RemoveRange(await db.Bookmarks
            .Where(b => b.AccountId == account)
            .ToListAsync(context.CancellationToken));
    }
}

/// <summary>The inbox of the Reactions schema for <see cref="ReactionsAccountDeletedConsumer"/> (ADR-0005).</summary>
public sealed class ReactionsAccountDeletedConsumerDefinition
    : ModuleConsumerDefinition<ReactionsAccountDeletedConsumer, ReactionsDbContext>;

/// <summary>What the workers host needs of the Reactions module: its database and its consumers (ADR-0005).</summary>
public static class ReactionsWorkers
{
    /// <summary>The module's database in the workers host; its consumers come from <see cref="AddReactionsConsumers"/>.</summary>
    public static IServiceCollection AddReactionsWorkers(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleDbContext<ReactionsDbContext>(
            configuration.GetConnectionString(ReactionsModule.ConnectionStringName)!);
        return services;
    }

    /// <summary>The module's consumers with the inbox in its schema (ADR-0005): the erasure of a deleted account.</summary>
    public static IBusRegistrationConfigurator AddReactionsConsumers(this IBusRegistrationConfigurator bus)
    {
        ArgumentNullException.ThrowIfNull(bus);
        bus.AddConsumer<ReactionsAccountDeletedConsumer, ReactionsAccountDeletedConsumerDefinition>();
        bus.AddEntityFrameworkOutbox<ReactionsDbContext>(outbox =>
        {
            outbox.UseModulePostgres();
            outbox.DuplicateDetectionWindow = TimeSpan.FromDays(1);
        });
        return bus;
    }
}
