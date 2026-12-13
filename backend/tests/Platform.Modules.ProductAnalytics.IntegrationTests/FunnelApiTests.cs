using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Platform.Analytics;
using Platform.Caching;
using Platform.Modules.Identity;
using Platform.Modules.Identity.Contracts;
using Platform.Testing.Api;
using Platform.Testing.Containers;

namespace Platform.Modules.ProductAnalytics.IntegrationTests;

/// <summary>The Api host on PostgreSQL and Redis in Testcontainers, signed in by the test scheme.</summary>
public sealed class ProductAnalyticsApi : IntegrationApiFactory
{
    public ProductAnalyticsApi(PostgresFixture postgres, RedisFixture redis)
        : base(postgres, redis) => WithModule(services => services.AddTestAuthentication());
}

/// <summary>
/// E17-09 (ADR-0268) on real databases: a guest's funnel steps go through the buffer to a real ClickHouse and come back
/// to an admin as funnels; nothing but the random attempt id, the step and the day is stored; a moderator and a guest do
/// not see the funnels; a wrong step and a wrong period are refused.
/// </summary>
public sealed class FunnelApiTests(ProductAnalyticsApi api, ClickHouseFixture clickHouse)
    : IClassFixture<ProductAnalyticsApi>, IClassFixture<ClickHouseFixture>, IAsyncLifetime
{
    private Guid _admin;
    private Guid _moderator;
    private string _database = string.Empty;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _admin = await SaveAccountAsync(1, "funnels-admin@example.com");
        _moderator = await SaveAccountAsync(2, "funnels-moderator@example.com");
        await GrantAsync(_admin, Roles.Admin);
        await GrantAsync(_moderator, Roles.Moderator);
        _database = await clickHouse.CreateDatabaseAsync();
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task GuestsStepsBecomeFunnelsTheAdminSees()
    {
        await using var host = api.WithWebHostBuilder(Analytics());
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var writer = Guid.NewGuid();
        foreach (var step in new[] { "opened", "code-sent", "confirmed", "onboarded" })
        {
            Assert.Equal(HttpStatusCode.NoContent, await StepAsync(host, "signup", step, first));
        }

        Assert.Equal(HttpStatusCode.NoContent, await StepAsync(host, "signup", "opened", second));
        // The same step of the same attempt again: kept once.
        Assert.Equal(HttpStatusCode.NoContent, await StepAsync(host, "signup", "opened", second));
        Assert.Equal(HttpStatusCode.NoContent, await StepAsync(host, "publishing", "editor-opened", writer));
        Assert.Equal(HttpStatusCode.NoContent, await StepAsync(host, "publishing", "published", writer));
        await DeliverAsync(host);

        var (status, funnels) = await ReadAsync(host, "/api/v1/admin/funnels", _admin);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(funnels.GetProperty("available").GetBoolean());
        Assert.Equal(
            ["signup:opened:2/2", "signup:code-sent:1/1", "signup:confirmed:1/1", "signup:onboarded:1/1",
             "publishing:editor-opened:1/1", "publishing:draft-saved:0/0", "publishing:published:0/1"],
            Lines(funnels));
        // Only the attempt, the step and the day are stored: no account, address or browser; docs/ANALYTICS.md says so.
        var columns = await clickHouse.QueryAsync(
            _database,
            "SELECT name, type FROM system.columns WHERE database = currentDatabase() AND table = 'funnel_events' ORDER BY position FORMAT TSVRaw");
        Assert.Equal(
            ["event_id\tUUID", "funnel\tLowCardinality(String)", "step\tLowCardinality(String)", "attempt\tUUID", "day\tDate"],
            columns.Split('\n'));
        Assert.Equal(columns.Split('\n'), DescribedColumns());
        Assert.Equal("7", await clickHouse.QueryAsync(_database, "SELECT count() FROM funnel_events FINAL"));
    }

    [Fact]
    public async Task OnlyAnAdminSeesTheFunnels()
    {
        await using var host = api.WithWebHostBuilder(Analytics());

        Assert.Equal(HttpStatusCode.Forbidden, (await ReadAsync(host, "/api/v1/admin/funnels", _moderator)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await ReadAsync(host, "/api/v1/admin/funnels", null)).Status);
    }

    [Fact]
    public async Task AWrongStepOrPeriodIsRefused()
    {
        await using var host = api.WithWebHostBuilder(Analytics());

        Assert.Equal(HttpStatusCode.BadRequest, await StepAsync(host, "signup", "published", Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.BadRequest, await StepAsync(host, "checkout", "opened", Guid.NewGuid()));
        var (status, problem) = await ReadAsync(host, "/api/v1/admin/funnels?from=2026-12-10&to=2026-12-01", _admin);
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.True(problem.GetProperty("errors").TryGetProperty("from", out _));
    }

    [Fact]
    public async Task WithTheAnalyticsDatabaseAwayTheFunnelsAreUnavailableNotAnError()
    {
        await using var down = api.WithWebHostBuilder(Analytics(new Uri("http://127.0.0.1:9/")));

        var (status, funnels) = await ReadAsync(down, "/api/v1/admin/funnels", _admin);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.False(funnels.GetProperty("available").GetBoolean());
        Assert.All(Lines(funnels), line => Assert.EndsWith(":0/0", line, StringComparison.Ordinal));
    }

    /// <summary>The columns the section `funnel_events` of docs/ANALYTICS.md describes, as name and type.</summary>
    private static List<string> DescribedColumns()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(dir!.FullName, "compose.yaml")))
        {
            dir = dir.Parent;
        }

        var document = File.ReadAllText(Path.Combine(dir.FullName, "docs", "ANALYTICS.md"));
        var section = document[document.IndexOf("## `funnel_events`", StringComparison.Ordinal)..];
        return
        [
            .. Regex.Matches(section, @"^\| `([a-z_]+)` \| `([^`]+)` \|", RegexOptions.Multiline)
                .Select(m => $"{m.Groups[1].Value}\t{m.Groups[2].Value}"),
        ];
    }

    private static List<string> Lines(JsonElement funnels) =>
    [
        .. funnels.GetProperty("funnels").EnumerateArray().SelectMany(f => f.GetProperty("steps").EnumerateArray()
            .Select(s => $"{f.GetProperty("funnel").GetString()}:{s.GetProperty("step").GetString()}:"
                         + $"{s.GetProperty("attempts").GetInt64()}/{s.GetProperty("reached").GetInt64()}")),
    ];

    private async Task DeliverAsync<TEntry>(WebApplicationFactory<TEntry> host)
        where TEntry : class
    {
        var buffer = host.Services.GetRequiredService<IWriteBuffer>();
        using var sink = new ClickHouseSink(
            new ClickHouseOptions(clickHouse.Url, _database, ClickHouseFixture.User, ClickHouseFixture.Password));
        while (await buffer.ClaimAsync(FunnelEvents.Stream.Buffer, TimeSpan.FromMinutes(1), Ct) is { } batch)
        {
            await sink.InsertAsync(FunnelEvents.Stream, batch.Id, batch.Entries, Ct);
            await buffer.CompleteAsync(batch, Ct);
        }
    }

    private static async Task<HttpStatusCode> StepAsync<TEntry>(
        WebApplicationFactory<TEntry> host, string funnel, string step, Guid attempt)
        where TEntry : class
    {
        using var client = host.CreateClient();
        using var response = await client.PostAsJsonAsync(
            "/api/v1/analytics/funnel-steps", new { funnel, step, attempt }, Ct);
        return response.StatusCode;
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> ReadAsync<TEntry>(
        WebApplicationFactory<TEntry> host, string path, Guid? account)
        where TEntry : class
    {
        using var client = host.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (account is { } id)
        {
            request.As(id.ToString("D"));
        }

        using var response = await client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    private Action<IWebHostBuilder> Analytics(Uri? url = null) =>
        builder =>
        {
            builder.UseSetting(AnalyticsSettings.ProviderKey, nameof(AnalyticsProvider.ClickHouse));
            builder.UseSetting(AnalyticsSettings.UrlKey, (url ?? clickHouse.Url).ToString());
            builder.UseSetting(AnalyticsSettings.DatabaseKey, _database);
            builder.UseSetting(AnalyticsSettings.UserKey, ClickHouseFixture.User);
            builder.UseSetting(AnalyticsSettings.PasswordKey, ClickHouseFixture.Password);
        };

    private async Task<Guid> SaveAccountAsync(int number, string email)
    {
        var account = new Account
        {
            Id = Guid.CreateVersion7(api.Time.GetUtcNow().AddSeconds(number)),
            CreatedAt = api.Time.GetUtcNow(),
        };
        account.ConfirmEmail(email, email, api.Time.GetUtcNow());
        await api.SaveAsync<IdentityDbContext>(account);
        return account.Id;
    }

    private async Task GrantAsync(Guid account, string role)
    {
        await using var connection = new NpgsqlConnection(api.DatabaseConnectionString);
        await connection.OpenAsync(Ct);
        await using var insert = new NpgsqlCommand(
            "INSERT INTO identity.account_roles (account_id, role, granted_at) VALUES (@a, @r, now())", connection);
        insert.Parameters.AddWithValue("a", account);
        insert.Parameters.AddWithValue("r", role);
        await insert.ExecuteNonQueryAsync(Ct);
    }
}
