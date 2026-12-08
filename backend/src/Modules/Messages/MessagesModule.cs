using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Platform.Http;
using Platform.Modules.Media.Contracts;
using Platform.Persistence;

namespace Platform.Modules.Messages;

/// <summary>The Messages module in the API host (E13-01, ADR-0201): its database and the API of the dialogs.</summary>
public static class MessagesModule
{
    /// <summary>The platform database, as in the migrator (ADR-0004).</summary>
    public const string ConnectionStringName = "Platform";

    public static WebApplicationBuilder AddMessagesModule(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddModuleDbContext<MessagesDbContext>(
            builder.Configuration.GetConnectionString(ConnectionStringName)!);
        builder.Services.AddApiEndpoints<DialogEndpoints>();
        builder.Services.AddApiEndpoints<MessageActionEndpoints>();
        // Who may write to whom: the black list and «Кто может писать мне» (E13-08, ADR-0204).
        builder.Services.AddScoped<MessageGate>();
        // How many new dialogs and how many people with the same text (E13-09, ADR-0218).
        builder.Services.AddSingleton(MessageAntispamSettings.ReadLimits(builder.Configuration));
        builder.Services.AddScoped<MessageAntispam>();
        return builder;
    }

    /// <summary>
    /// The module in the workers host (E13-04, ADR-0215): its database and the files its messages name, so the cleanup of
    /// unused files (ADR-0193) keeps them.
    /// </summary>
    public static IServiceCollection AddMessagesWorkers(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleDbContext<MessagesDbContext>(configuration.GetConnectionString(ConnectionStringName)!);
        services.AddScoped<IMediaReferences, MessageMediaReferences>();
        return services;
    }
}
