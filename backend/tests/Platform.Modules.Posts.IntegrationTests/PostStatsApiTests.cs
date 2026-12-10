using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Platform.Analytics;
using Platform.Caching;
using Platform.Testing.Api;
using Platform.Testing.Containers;
using Platform.Testing.Data;

namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>
/// E16-19: the statistics of a post (FR-STATS, ADR-0251) — counted views go through the buffer to a real ClickHouse and
/// come back to the author by day and by source; nobody else sees them.
/// </summary>
public sealed class PostStatsApiTests(PostsApi api, ClickHouseFixture clickHouse)
    : IClassFixture<PostsApi>, IClassFixture<ClickHouseFixture>, IAsyncLifetime
{
    private const string _chrome =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36";

    private Guid _author;
    private string _database = string.Empty;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _author = Guid.CreateVersion7(api.Time.GetUtcNow());
        _database = await clickHouse.CreateDatabaseAsync();
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task TheAuthorSeesImpressionsOpeningsReadThroughsAndSources()
    {
        await using var host = api.WithWebHostBuilder(Analytics());
        var post = await SavePostAsync();
        var first = Guid.CreateVersion7();
        var second = Guid.CreateVersion7();
        await ReportAsync(host, $"/api/v1/posts/{post.Id}/open?source=feed", first);
        await ReportAsync(host, $"/api/v1/posts/{post.Id}/open?source=telegram", second);
        await ReportAsync(host, $"/api/v1/posts/{post.Id}/open?source=somewhere", null);
        await ReportAsync(host, $"/api/v1/posts/{post.Id}/open?source=feed", _author);
        await ReportAsync(host, "/api/v1/posts/impressions", first, new { postIds = new[] { post.Id } });
        await ReportAsync(host, $"/api/v1/posts/{post.Id}/read-through", second);
        await ReportAsync(host, $"/api/v1/posts/{post.Id}/read-through", second);
        await ReportAsync(host, $"/api/v1/posts/{post.Id}/read-through", _author);
        await DeliverAsync(host);

        var stats = await StatsAsync(host, post.Id, _author);

        Assert.True(stats.GetProperty("available").GetBoolean());
        Assert.Equal("native", stats.GetProperty("origin").GetString());
        Assert.Equal(3, stats.GetProperty("viewCount").GetInt32());
        Assert.Equal((1, 3, 1), Totals(stats));
        Assert.Equal(PostStatsEndpoints.DefaultDays, stats.GetProperty("days").GetArrayLength());
        var today = stats.GetProperty("days")[PostStatsEndpoints.DefaultDays - 1];
        Assert.Equal(Today().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), today.GetProperty("day").GetString());
        Assert.Equal(3, today.GetProperty("opens").GetInt64());
        Assert.Equal(
            ["feed:1", "telegram:1", "unknown:1"],
            stats.GetProperty("sources").EnumerateArray()
                .Select(s => $"{s.GetProperty("source").GetString()}:{s.GetProperty("opens").GetInt64()}"));
    }

    [Fact]
    public async Task ANewViewShowsAfterOneFlushAndOneDeliveryWithNothingCached()
    {
        await using var host = api.WithWebHostBuilder(Analytics());
        var post = await SavePostAsync();
        Assert.Equal((0, 0, 0), Totals(await StatsAsync(host, post.Id, _author)));

        await ReportAsync(host, $"/api/v1/posts/{post.Id}/open?source=search", Guid.CreateVersion7());
        await DeliverAsync(host);

        Assert.Equal((0, 1, 0), Totals(await StatsAsync(host, post.Id, _author)));
        // The pause of the delivery, the only wait between a view and the statistics, is never longer than an hour.
        Assert.True(AnalyticsSettings.DeliverySecondsLimit <= 3600);
    }

    [Fact]
    public async Task OnlyTheAuthorSeesTheStatistics()
    {
        await using var host = api.WithWebHostBuilder(Analytics());
        var post = await SavePostAsync();
        using var client = host.CreateClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(client, $"/api/v1/posts/{post.Id}/stats", null)).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await GetAsync(client, $"/api/v1/posts/{post.Id}/stats", Guid.CreateVersion7())).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await GetAsync(client, $"/api/v1/posts/{Guid.CreateVersion7()}/stats", _author)).StatusCode);
    }

    [Fact]
    public async Task ThePeriodIsChosenAndChecked()
    {
        await using var host = api.WithWebHostBuilder(Analytics());
        var post = await SavePostAsync();
        await ReportAsync(host, $"/api/v1/posts/{post.Id}/open", Guid.CreateVersion7());
        await DeliverAsync(host);
        var today = Today();
        var yesterday = today.AddDays(-1);

        var past = await StatsAsync(host, post.Id, _author, $"?from={Day(yesterday.AddDays(-6))}&to={Day(yesterday)}");
        Assert.Equal((0, 0, 0), Totals(past));
        Assert.Equal(7, past.GetProperty("days").GetArrayLength());
        Assert.Equal(Day(yesterday), past.GetProperty("to").GetString());

        var day = await StatsAsync(host, post.Id, _author, $"?from={Day(today)}&to={Day(today)}");
        Assert.Equal((0, 1, 0), Totals(day));
        Assert.Equal(1, day.GetProperty("days").GetArrayLength());

        using var client = host.CreateClient();
        foreach (var wrong in new[]
                 {
                     $"?from={Day(today)}&to={Day(yesterday)}",
                     $"?from={Day(today.AddDays(-PostStatsEndpoints.MaxDays))}&to={Day(today)}",
                     "?from=01.12.2026",
                 })
        {
            var response = await GetAsync(client, $"/api/v1/posts/{post.Id}/stats{wrong}", _author);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
    }

    [Fact]
    public async Task WithoutTheAnalyticsDatabaseTheNumbersAreUnavailable()
    {
        var post = await SavePostAsync();
        await ReportAsync(api, $"/api/v1/posts/{post.Id}/open", Guid.CreateVersion7());
        await api.Services.GetRequiredService<ViewFlusher>().FlushAsync(Ct);

        var stats = await StatsAsync(api, post.Id, _author);

        Assert.False(stats.GetProperty("available").GetBoolean());
        Assert.Equal((0, 0, 0), Totals(stats));
        Assert.Equal(1, stats.GetProperty("viewCount").GetInt32());

        // A database that does not answer reads the same way.
        await using var down = api.WithWebHostBuilder(Analytics(new Uri("http://127.0.0.1:9/")));
        Assert.False((await StatsAsync(down, post.Id, _author)).GetProperty("available").GetBoolean());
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

    private DateOnly Today() => DateOnly.FromDateTime(api.Time.GetUtcNow().ToOffset(TimeSpan.FromHours(3)).DateTime);

    private static string Day(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static (long Impressions, long Opens, long ReadThroughs) Totals(JsonElement stats) => (
        stats.GetProperty("impressions").GetInt64(),
        stats.GetProperty("opens").GetInt64(),
        stats.GetProperty("readThroughs").GetInt64());

    private async Task<Post> SavePostAsync()
    {
        var post = new PostFactory(api.Data).Build();
        var mine = Post.CreateDraft(_author, post.BlogId, post.Title, post.Body, api.Time.GetUtcNow());
        mine.Publish(api.Time.GetUtcNow());
        await api.SaveAsync<PostsDbContext>(mine);
        return mine;
    }

    // The flush of the API, then what the workers do: the events of the buffer into ClickHouse.
    private async Task DeliverAsync<TEntry>(WebApplicationFactory<TEntry> host)
        where TEntry : class
    {
        await host.Services.GetRequiredService<ViewFlusher>().FlushAsync(Ct);
        var buffer = host.Services.GetRequiredService<IWriteBuffer>();
        using var sink = new ClickHouseSink(
            new ClickHouseOptions(clickHouse.Url, _database, ClickHouseFixture.User, ClickHouseFixture.Password));
        while (await buffer.ClaimAsync(ViewEvents.Stream.Buffer, TimeSpan.FromMinutes(1), Ct) is { } batch)
        {
            await sink.InsertAsync(ViewEvents.Stream, batch.Id, batch.Entries, Ct);
            await buffer.CompleteAsync(batch, Ct);
        }
    }

    private static async Task<JsonElement> StatsAsync<TEntry>(
        WebApplicationFactory<TEntry> host, Guid postId, Guid account, string query = "")
        where TEntry : class
    {
        using var client = host.CreateClient();
        using var response = await GetAsync(client, $"/api/v1/posts/{postId}/stats{query}", account);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private static async Task<HttpResponseMessage> GetAsync(HttpClient client, string path, Guid? account)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (account is { } id)
        {
            request.As(id.ToString("D"));
        }

        return await client.SendAsync(request, Ct);
    }

    private static async Task ReportAsync<TEntry>(
        WebApplicationFactory<TEntry> host, string path, Guid? reader, object? body = null)
        where TEntry : class
    {
        using var client = host.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, path);
        request.Headers.TryAddWithoutValidation("User-Agent", _chrome);
        request.Content = body is null ? null : JsonContent.Create(body);
        if (reader is { } account)
        {
            request.As(account.ToString("D"));
        }

        using var response = await client.SendAsync(request, Ct);
        response.EnsureSuccessStatusCode();
    }
}
