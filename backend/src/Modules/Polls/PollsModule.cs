using MassTransit;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Platform.Http;
using Platform.Http.RateLimiting;
using Platform.Messaging;
using Platform.Modules.Polls.Contracts;
using Platform.Persistence;

namespace Platform.Modules.Polls;

/// <summary>
/// The Polls module in the API host (E05-16, ADR-0146): the polls of the posts' «Опрос» blocks for the Posts module
/// (<see cref="IPostPolls"/>), the votes and their API, and their database. In the workers host it erases the votes of
/// a deleted account (ADR-0087).
/// </summary>
public static class PollsModule
{
    /// <summary>The platform database, as in the migrator (ADR-0004).</summary>
    public const string ConnectionStringName = "Platform";

    public static WebApplicationBuilder AddPollsModule(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        AddDatabase(builder.Services, builder.Configuration);
        builder.Services.AddScoped<IPostPolls, PostPolls>();
        builder.Services.AddApiEndpoints<PollEndpoints>();
        builder.Services.AddRateLimitPolicy(PollsSettings.VotePolicy, PollsSettings.VotePolicyDefaults);
        return builder;
    }

    /// <summary>The module's database in the workers host; its consumers come from <see cref="AddPollsConsumers"/>.</summary>
    public static IServiceCollection AddPollsWorkers(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        AddDatabase(services, configuration);
        // The import of a channel saves the polls of the posts it makes (ADR-0241).
        services.AddScoped<IPostPolls, PostPolls>();
        return services;
    }

    /// <summary>The module's consumers with the inbox in its schema (ADR-0005); the module publishes nothing.</summary>
    public static IBusRegistrationConfigurator AddPollsConsumers(this IBusRegistrationConfigurator bus)
    {
        ArgumentNullException.ThrowIfNull(bus);
        bus.AddConsumer<PollsAccountDeletedConsumer, PollsAccountDeletedConsumerDefinition>();
        bus.AddEntityFrameworkOutbox<PollsDbContext>(outbox =>
        {
            outbox.UseModulePostgres();
            outbox.DuplicateDetectionWindow = TimeSpan.FromDays(1);
        });
        return bus;
    }

    private static void AddDatabase(IServiceCollection services, IConfiguration configuration) =>
        services.AddModuleDbContext<PollsDbContext>(configuration.GetConnectionString(ConnectionStringName)!);
}
