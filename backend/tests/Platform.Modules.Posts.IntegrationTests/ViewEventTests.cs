using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Analytics;
using Platform.Caching;
using Platform.Testing.Api;
using Platform.Testing.Data;

namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>
/// E16-18: counted impressions and openings become events for the analytics database (ADR-0234). They wait in Redis; no
/// analytics database runs here, and the counters of the site do not notice. The delivery itself is covered by
/// Platform.Analytics.IntegrationTests.
/// </summary>
public sealed class ViewEventTests(PostsApi api) : IClassFixture<PostsApi>, IAsyncLifetime
{
    private const string _chrome =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36";

    private Guid _author;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _author = Guid.CreateVersion7(api.Time.GetUtcNow());
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task EveryCountedViewIsOneEventWithoutItsViewer()
    {
        await using var host = api.WithWebHostBuilder(Analytics());
        var post = await SavePostAsync();
        var reader = Guid.CreateVersion7();
        await ReportAsync(host, $"/api/v1/posts/{post.Id}/open", reader);
        await ReportAsync(host, $"/api/v1/posts/{post.Id}/open", reader);
        await ReportAsync(host, $"/api/v1/posts/{post.Id}/open", null);
        await ReportAsync(host, $"/api/v1/posts/{post.Id}/open", _author);
        await ReportAsync(host, "/api/v1/posts/impressions", reader, new { postIds = new[] { post.Id, Guid.NewGuid() } });
        await ReportAsync(host, $"/api/v1/posts/{post.Id}/reading", reader, new { seconds = 30 });

        await FlushAsync(host);

        var lines = await TakeEventsAsync(host);
        var events = lines.Select(l => JsonDocument.Parse(l).RootElement).ToList();
        Assert.Equal(
            [ViewEvents.Impression, ViewEvents.Open, ViewEvents.Open],
            events.Select(e => e.GetProperty("kind").GetString()!).Order(StringComparer.Ordinal));
        var now = api.Time.GetUtcNow().UtcDateTime;
        Assert.All(events, e =>
        {
            Assert.Equal(
                ["event_id", "kind", "post_id", "blog_id", "hour", "source"], e.EnumerateObject().Select(p => p.Name));
            Assert.Equal(post.Id, e.GetProperty("post_id").GetGuid());
            Assert.Equal(post.BlogId, e.GetProperty("blog_id").GetGuid());
            Assert.Equal(now.Date.AddHours(now.Hour), e.GetProperty("hour").GetDateTime());
        });
        Assert.Equal(2, await ViewCountAsync(post.Id));
    }

    [Fact]
    public async Task ViewsAppliedAgainMakeNoNewEvents()
    {
        await using var host = api.WithWebHostBuilder(Analytics());
        var post = await SavePostAsync();
        await ReportAsync(host, $"/api/v1/posts/{post.Id}/open", Guid.CreateVersion7());
        var buffer = host.Services.GetRequiredService<IWriteBuffer>();
        var abandoned = await buffer.ClaimAsync(ViewFlusher.Buffer, ViewFlusher.Lease, Ct);
        api.Time.Advance(ViewFlusher.Lease + TimeSpan.FromSeconds(1));
        await FlushAsync(host);
        Assert.Single(await TakeEventsAsync(host));

        // Redis lost the marks and the same view came again: the database knows it was counted.
        foreach (var entry in abandoned!.Entries)
        {
            await buffer.AppendAsync(ViewFlusher.Buffer, entry, Ct);
        }

        await FlushAsync(host);
        Assert.Empty(await TakeEventsAsync(host));
    }

    [Fact]
    public async Task CountersGoOnWhenNobodyTakesTheEvents()
    {
        await using var host = api.WithWebHostBuilder(Analytics((AnalyticsSettings.MaxPendingKey, "2")));
        var post = await SavePostAsync();
        for (var i = 0; i < 5; i++)
        {
            await ReportAsync(host, $"/api/v1/posts/{post.Id}/open", Guid.CreateVersion7());
            await FlushAsync(host);
        }

        Assert.Equal(5, await ViewCountAsync(post.Id));
        Assert.Equal(2, (await TakeEventsAsync(host)).Count);
    }

    [Fact]
    public async Task NothingIsKeptWhileAnalyticsIsOff()
    {
        var post = await SavePostAsync();
        await ReportAsync(api, $"/api/v1/posts/{post.Id}/open", Guid.CreateVersion7());

        await FlushAsync(api);

        Assert.Equal(1, await ViewCountAsync(post.Id));
        Assert.Empty(await TakeEventsAsync(api));
    }

    private static Action<IWebHostBuilder> Analytics(params (string Key, string Value)[] settings) =>
        builder =>
        {
            // No ClickHouse runs here: the API only appends events and never talks to it.
            builder.UseSetting(AnalyticsSettings.ProviderKey, nameof(AnalyticsProvider.ClickHouse));
            foreach (var (key, value) in settings)
            {
                builder.UseSetting(key, value);
            }
        };

    private async Task<Post> SavePostAsync()
    {
        var post = new PostFactory(api.Data).Build();
        var mine = Post.CreateDraft(_author, post.BlogId, post.Title, post.Body, api.Time.GetUtcNow());
        mine.Publish(api.Time.GetUtcNow());
        await api.SaveAsync<PostsDbContext>(mine);
        return mine;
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

    private static Task<int> FlushAsync<TEntry>(WebApplicationFactory<TEntry> host)
        where TEntry : class =>
        host.Services.GetRequiredService<ViewFlusher>().FlushAsync(Ct);

    private static async Task<IReadOnlyList<string>> TakeEventsAsync<TEntry>(WebApplicationFactory<TEntry> host)
        where TEntry : class
    {
        var buffer = host.Services.GetRequiredService<IWriteBuffer>();
        var batch = await buffer.ClaimAsync(ViewEvents.Stream.Buffer, TimeSpan.FromMinutes(1), Ct);
        if (batch is null)
        {
            return [];
        }

        await buffer.CompleteAsync(batch, Ct);
        return batch.Entries;
    }

    private async Task<int> ViewCountAsync(Guid postId)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PostsDbContext>().Posts
            .Where(p => p.Id == postId).Select(p => p.ViewCount).SingleAsync(Ct);
    }
}
