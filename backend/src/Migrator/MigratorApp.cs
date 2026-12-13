using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Platform.Configuration;
using Platform.Modules.FeatureFlags;
using Platform.Modules.Identity;
using Platform.Modules.Identity.Access;
using Platform.Modules.Identity.Merge;
using Platform.Persistence;

namespace Platform.Migrator;

/// <summary>
/// The migration command. Positional words choose the command, options are configuration keys in the
/// <c>--Key=value</c> form, for example <c>--ConnectionStrings:Platform=Host=...</c>.
/// </summary>
public static class MigratorApp
{
    public const string ConnectionStringName = "Platform";

    /// <summary>The settings the command checks before it runs (ADR-0007); described in docs/CONFIG.md.</summary>
    public static IReadOnlyList<Setting> Settings { get; } =
    [
        new($"ConnectionStrings:{ConnectionStringName}",
            "PostgreSQL of the platform, Npgsql format: Host=...;Port=...;Database=...;Username=...;Password=...")
        {
            Secret = true,
            RequiredWhen = Setting.Always,
        },
    ];

    public const string Usage = "usage: migrate | status | rollback <schema> | flags [set <name> on|off] | roles [grant|revoke <email|account-id> <role> | audit] | merge-plan <export.json> [<report.json>]";

    /// <param name="addModules">The module databases to migrate; <see cref="ModuleCatalog"/> when omitted.</param>
    public static async Task<int> RunAsync(
        string[] args,
        TextWriter output,
        TextWriter error,
        Action<IServiceCollection, string>? addModules = null)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        var words = args.TakeWhile(a => !a.StartsWith('-')).ToArray();
        var options = args.Skip(words.Length).ToArray();
        var command = words.FirstOrDefault() ?? "migrate";

        // appsettings*.json are read next to the binary, whatever directory the command runs from.
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            Args = options,
            ContentRootPath = AppContext.BaseDirectory,
        });
        try
        {
            builder.ConfigurePlatform(Settings);
        }
        catch (InvalidConfigurationException e)
        {
            await error.WriteLineAsync(e.Message);
            return 2;
        }

        var connectionString = builder.Configuration.GetConnectionString(ConnectionStringName)!;

        (addModules ?? ModuleCatalog.AddModuleDatabases)(builder.Services, connectionString);
        builder.Services.AddSingleton<ModuleMigrator>();
        using var host = builder.Build();

        try
        {
            var migrator = host.Services.GetRequiredService<ModuleMigrator>();
            switch (command, words.Length)
            {
                case ("migrate", 1) or ("migrate", 0):
                    await migrator.MigrateAsync(output);
                    return 0;
                case ("status", 1):
                    await migrator.StatusAsync(output);
                    return 0;
                case ("rollback", 2):
                    await migrator.RollbackLastAsync(words[1], output);
                    return 0;
                case ("flags", _):
                    // The flags of features (ADR-0125): listed or switched on a stand, without a deploy.
                    await using (var scope = host.Services.CreateAsyncScope())
                    {
                        return await FeatureFlagCommand.RunAsync(
                            scope.ServiceProvider.GetRequiredService<IFeatureFlags>(), words[1..], output, error);
                    }

                case ("roles", _):
                    // The platform roles (ADR-0168): the first admin is granted here, before the admin API is usable.
                    await using (var scope = host.Services.CreateAsyncScope())
                    {
                        var roles = new AccountRoles(
                            scope.ServiceProvider.GetRequiredService<IdentityDbContext>(), TimeProvider.System);
                        return await RoleCommand.RunAsync(roles, words[1..], output, error);
                    }

                case ("merge-plan", _):
                    // The dry run of the account merge (ADR-0269): a report of matches and conflicts, nothing written.
                    await using (var scope = host.Services.CreateAsyncScope())
                    {
                        var planner = new AccountMergePlanner(
                            scope.ServiceProvider.GetRequiredService<IdentityDbContext>(), TimeProvider.System);
                        return await MergePlanCommand.RunAsync(planner, words[1..], output, error);
                    }

                default:
                    await error.WriteLineAsync(Usage);
                    return 2;
            }
        }
#pragma warning disable CA1031 // The command reports any failure as a non-zero exit code.
        catch (Exception e)
#pragma warning restore CA1031
        {
            await error.WriteLineAsync($"{command} failed: {e.Message}");
            return 1;
        }
    }
}
