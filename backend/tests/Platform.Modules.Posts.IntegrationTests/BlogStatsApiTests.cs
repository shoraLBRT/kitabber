using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Analytics;
using Platform.Caching;
using Platform.Modules.Blogs;
using Platform.Modules.Blogs.Subscriptions;
using Platform.Testing.Api;
using Platform.Testing.Containers;
using Platform.Testing.Data;

namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>
/// E16-20: the statistics of a blog (FR-STATS, ADR-0252) — the openings of its posts by day from a real ClickHouse, the
/// subscribers from the Blogs module and the posts opened most; only the owner of the blog or the topic sees them.
/// </summary>
public sealed class BlogStatsApiTests(PostsApi api, ClickHouseFixture clickHouse)
    : IClassFixture<PostsApi>, IClassFixture<ClickHouseFixture>, IAsyncLifetime
{
    private const string _chrome =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36";

    private Guid _owner;
    private Subsite _blog = null!;
    private string _database = string.Empty;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        var now = api.Time.GetUtcNow();
        _owner = Guid.CreateVersion7(now);
        _blog = Subsite.CreatePersonal(_owner, now);
        await api.SaveAsync<BlogsDbContext>(_blog);
        _database = await clickHouse.CreateDatabaseAsync();
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task TheOwnerSeesOpeningsByDaySubscribersAndTopPosts()
    {
        await using var host = api.WithWebHostBuilder(Analytics());
        var popular = await SavePostAsync(_blog.Id, "Популярный");
        var quiet = await SavePostAsync(_blog.Id, "Тихий");
        var deleted = await SavePostAsync(_blog.Id, "Удалённый");
        var elsewhere = await SavePostAsync(Guid.CreateVersion7(), "В другом блоге");
        foreach (var reader in Enumerable.Range(0, 3).Select(_ => Guid.CreateVersion7()))
        {
            await ReportAsync(host, $"/api/v1/posts/{popular.Id}/open?source=feed", reader);
            await ReportAsync(host, $"/api/v1/posts/{deleted.Id}/open", reader);
        }

        var one = Guid.CreateVersion7();
        await ReportAsync(host, $"/api/v1/posts/{quiet.Id}/open", one);
        await ReportAsync(host, $"/api/v1/posts/{quiet.Id}/read-through", one);
        await ReportAsync(host, "/api/v1/posts/impressions", one, new { postIds = new[] { popular.Id, quiet.Id } });
        await ReportAsync(host, $"/api/v1/posts/{elsewhere.Id}/open", one);
        await DeliverAsync(host);
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PostsDbContext>();
            (await db.Posts.SingleAsync(p => p.Id == deleted.Id, Ct)).Delete(api.Time.GetUtcNow());
            await db.SaveChangesAsync(Ct);
        }

        var now = api.Time.GetUtcNow();
        await api.SaveAsync<BlogsDbContext>(
            Subscription.Create(Guid.CreateVersion7(), _blog.Id, now),
            Subscription.Create(Guid.CreateVersion7(), _blog.Id, now.AddDays(-3)),
            Subscription.Create(Guid.CreateVersion7(), _blog.Id, now.AddDays(-60)));

        var stats = await StatsAsync(host, _blog.Id, _owner);

        Assert.True(stats.GetProperty("available").GetBoolean());
        Assert.Equal("personal", stats.GetProperty("kind").GetString());
        Assert.Equal((2, 7, 1), Totals(stats));
        Assert.Equal(3, stats.GetProperty("subscribers").GetInt32());
        Assert.Equal(2, stats.GetProperty("newSubscribers").GetInt32());
        var days = stats.GetProperty("days");
        Assert.Equal(PostStatsEndpoints.DefaultDays, days.GetArrayLength());
        var today = days[PostStatsEndpoints.DefaultDays - 1];
        Assert.Equal(Day(Today()), today.GetProperty("day").GetString());
        Assert.Equal(7, today.GetProperty("opens").GetInt64());
        Assert.Equal(1, today.GetProperty("newSubscribers").GetInt32());
        Assert.Equal(2, days.EnumerateArray().Sum(d => d.GetProperty("newSubscribers").GetInt32()));

        // The deleted post is left out of the top, though it was opened more than the quiet one.
        Assert.Equal(
            ["Популярный:3:1:0", "Тихий:1:1:1"],
            stats.GetProperty("topPosts").EnumerateArray().Select(p =>
                $"{p.GetProperty("title").GetString()}:{p.GetProperty("opens").GetInt64()}:"
                + $"{p.GetProperty("impressions").GetInt64()}:{p.GetProperty("readThroughs").GetInt64()}"));
    }

    [Fact]
    public async Task OnlyTheOwnerOfTheBlogOrTheTopicSeesTheStatistics()
    {
        await using var host = api.WithWebHostBuilder(Analytics());
        using var client = host.CreateClient();
        var path = $"/api/v1/blogs/{_blog.Id}/stats";

        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(client, path, null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync(client, path, Guid.CreateVersion7())).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await GetAsync(client, $"/api/v1/blogs/{Guid.CreateVersion7()}/stats", _owner)).StatusCode);

        var now = api.Time.GetUtcNow();
        var topic = Subsite.CreateTopic("Наука", $"science{_owner.ToString("N")[..8]}", _owner, now);
        await api.SaveAsync<BlogsDbContext>(topic);
        var post = await SavePostAsync(topic.Id, "В теме");
        await ReportAsync(host, $"/api/v1/posts/{post.Id}/open", Guid.CreateVersion7());
        await DeliverAsync(host);

        var stats = await StatsAsync(host, topic.Id, _owner);
        Assert.Equal("topic", stats.GetProperty("kind").GetString());
        Assert.Equal((0, 1, 0), Totals(stats));
        Assert.Equal(post.Id, stats.GetProperty("topPosts")[0].GetProperty("postId").GetGuid());
    }

    [Fact]
    public async Task ThePeriodIsChosenAndChecked()
    {
        await using var host = api.WithWebHostBuilder(Analytics());
        var post = await SavePostAsync(_blog.Id, "Пост");
        await ReportAsync(host, $"/api/v1/posts/{post.Id}/open", Guid.CreateVersion7());
        await DeliverAsync(host);
        var today = Today();
        var yesterday = today.AddDays(-1);

        var past = await StatsAsync(host, _blog.Id, _owner, $"?from={Day(yesterday.AddDays(-6))}&to={Day(yesterday)}");
        Assert.Equal((0, 0, 0), Totals(past));
        Assert.Equal(7, past.GetProperty("days").GetArrayLength());
        Assert.Empty(past.GetProperty("topPosts").EnumerateArray());

        using var client = host.CreateClient();
        foreach (var wrong in new[]
                 {
                     $"?from={Day(today)}&to={Day(yesterday)}",
                     $"?from={Day(today.AddDays(-PostStatsEndpoints.MaxDays))}&to={Day(today)}",
                     "?to=10.12.2026",
                 })
        {
            var response = await GetAsync(client, $"/api/v1/blogs/{_blog.Id}/stats{wrong}", _owner);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
    }

    [Fact]
    public async Task WithoutTheAnalyticsDatabaseTheViewsAreUnavailableButTheSubscribersAreThere()
    {
        await api.SaveAsync<BlogsDbContext>(Subscription.Create(Guid.CreateVersion7(), _blog.Id, api.Time.GetUtcNow()));

        var stats = await StatsAsync(api, _blog.Id, _owner);
        Assert.False(stats.GetProperty("available").GetBoolean());
        Assert.Equal((0, 0, 0), Totals(stats));
        Assert.Equal(1, stats.GetProperty("subscribers").GetInt32());
        Assert.Equal(1, stats.GetProperty("newSubscribers").GetInt32());

        await using var down = api.WithWebHostBuilder(Analytics(new Uri("http://127.0.0.1:9/")));
        var unanswered = await StatsAsync(down, _blog.Id, _owner);
        Assert.False(unanswered.GetProperty("available").GetBoolean());
        Assert.Empty(unanswered.GetProperty("topPosts").EnumerateArray());
        Assert.Equal(1, unanswered.GetProperty("subscribers").GetInt32());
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

    private async Task<Post> SavePostAsync(Guid blogId, string title)
    {
        var post = new PostFactory(api.Data).Build();
        var author = blogId == _blog.Id ? _owner : Guid.CreateVersion7();
        var saved = Post.CreateDraft(author, blogId, title, post.Body, api.Time.GetUtcNow());
        saved.Publish(api.Time.GetUtcNow());
        await api.SaveAsync<PostsDbContext>(saved);
        return saved;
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
        WebApplicationFactory<TEntry> host, Guid blogId, Guid account, string query = "")
        where TEntry : class
    {
        using var client = host.CreateClient();
        using var response = await GetAsync(client, $"/api/v1/blogs/{blogId}/stats{query}", account);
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
