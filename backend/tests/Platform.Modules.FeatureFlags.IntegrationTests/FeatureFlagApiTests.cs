using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Migrator;
using Platform.Testing.Api;
using Platform.Testing.Containers;

namespace Platform.Modules.FeatureFlags.IntegrationTests;

/// <summary>The Api host on PostgreSQL and Redis in Testcontainers.</summary>
public sealed class FeatureFlagsApi(PostgresFixture postgres, RedisFixture redis) : IntegrationApiFactory(postgres, redis);

/// <summary>
/// E01-14 (ADR-0125): <c>GET /api/v1/feature-flags</c> gives every flag of the catalog with its default to anyone, and
/// a flag switched in the database — by the migrator's command on a stand or explicitly by a test — is what the very
/// next request of the running API gives: no deploy and no restart.
/// </summary>
public sealed class FeatureFlagApiTests(FeatureFlagsApi api) : IClassFixture<FeatureFlagsApi>, IAsyncLifetime
{
    private const string _flags = "/api/v1/feature-flags";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await api.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task GuestGetsEveryFlagWithItsDefault()
    {
        using var client = api.CreateClient();

        using var response = await client.GetAsync(_flags, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var flags = await FlagsOf(response);
        Assert.Equal(FeatureFlagCatalog.All.Select(f => f.Name).Order(), flags.Keys.Order());
        Assert.All(FeatureFlagCatalog.All, f => Assert.Equal(f.Default, flags[f.Name]));
    }

    [Fact]
    public async Task FlagSetExplicitlyIsWhatTheNextRequestGets()
    {
        using var client = api.CreateClient();
        Assert.False((await GetAsync(client))[FeatureFlagCatalog.PostEdit]);

        await SetAsync(FeatureFlagCatalog.PostEdit, true);
        Assert.True((await GetAsync(client))[FeatureFlagCatalog.PostEdit]);
        Assert.False((await GetAsync(client))[FeatureFlagCatalog.PostReport]);

        await SetAsync(FeatureFlagCatalog.PostEdit, false);
        Assert.False((await GetAsync(client))[FeatureFlagCatalog.PostEdit]);

        await using var scope = api.Services.CreateAsyncScope();
        var row = await scope.ServiceProvider.GetRequiredService<FeatureFlagsDbContext>().Flags.SingleAsync(Ct);
        Assert.Equal(api.Time.GetUtcNow(), row.UpdatedAt);
    }

    [Fact]
    public async Task MigratorCommandSwitchesAFlagOfTheRunningApi()
    {
        using var client = api.CreateClient();
        Assert.False((await GetAsync(client))[FeatureFlagCatalog.PostReport]);
        var database = $"--ConnectionStrings:Platform={api.DatabaseConnectionString}";
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exit = await MigratorApp.RunAsync(["flags", "set", "postReport", "on", database], output, error);

        Assert.True(exit == 0, error.ToString());
        Assert.True((await GetAsync(client))[FeatureFlagCatalog.PostReport]);

        using var list = new StringWriter();
        Assert.Equal(0, await MigratorApp.RunAsync(["flags", database], list, error));
        Assert.Contains("postReport: on", list.ToString(), StringComparison.Ordinal);
        Assert.Contains("postEdit: off", list.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task MigratorRefusesAnUnknownFlagAndChangesNothing()
    {
        using var error = new StringWriter();

        var exit = await MigratorApp.RunAsync(
            ["flags", "set", "darkMagic", "on", $"--ConnectionStrings:Platform={api.DatabaseConnectionString}"],
            TextWriter.Null,
            error);

        Assert.Equal(2, exit);
        Assert.Contains("Unknown flag 'darkMagic'", error.ToString(), StringComparison.Ordinal);
        await using var scope = api.Services.CreateAsyncScope();
        Assert.Equal(0, await scope.ServiceProvider.GetRequiredService<FeatureFlagsDbContext>().Flags.CountAsync(Ct));
    }

    [Fact]
    public async Task StoredRowOfAFlagThatIsNoLongerInTheCatalogIsIgnored()
    {
        await api.SaveAsync<FeatureFlagsDbContext>(
            new FeatureFlag { Name = "retiredFlag", Enabled = true, UpdatedAt = api.Time.GetUtcNow() });
        using var client = api.CreateClient();

        var flags = await GetAsync(client);

        Assert.DoesNotContain("retiredFlag", flags.Keys);
        Assert.Equal(FeatureFlagCatalog.All.Count, flags.Count);
    }

    private async Task SetAsync(string name, bool enabled)
    {
        await using var scope = api.Services.CreateAsyncScope();
        Assert.True(await scope.ServiceProvider.GetRequiredService<IFeatureFlags>().SetAsync(name, enabled, Ct));
    }

    private static async Task<Dictionary<string, bool>> GetAsync(HttpClient client)
    {
        using var response = await client.GetAsync(_flags, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await FlagsOf(response);
    }

    private static async Task<Dictionary<string, bool>> FlagsOf(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<FlagsBody>(Ct))!.Flags;

    private sealed record FlagsBody(Dictionary<string, bool> Flags);
}
