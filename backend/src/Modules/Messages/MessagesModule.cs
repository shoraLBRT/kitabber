using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Platform.Http;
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
        // Who may write to whom: the black list and «Кто может писать мне» (E13-08, ADR-0204).
        builder.Services.AddScoped<MessageGate>();
        return builder;
    }
}
