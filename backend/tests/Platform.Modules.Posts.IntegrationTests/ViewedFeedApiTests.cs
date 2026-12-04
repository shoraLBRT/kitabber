using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Blogs;
using Platform.Modules.Blogs.Subscriptions;
using Platform.Modules.Posts.Contracts;
using Platform.Testing.Api;
using Platform.Testing.Containers;

namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>A stand-in for «Скрывать просмотренные» of the Preferences module (E08-10): the readers who turned it on.</summary>
public sealed class FakeViewedPostsPreference : IViewedPostsPreference
{
    private readonly ConcurrentDictionary<Guid, bool> _hiding = new();

    public void Hide(Guid reader, bool hide = true) => _hiding[reader] = hide;

    public Task<bool> HidesViewedAsync(Guid accountId, CancellationToken cancellationToken) =>
        Task.FromResult(_hiding.GetValueOrDefault(accountId));
}

/// <summary>The Api host signed in by the test scheme, with <see cref="FakeViewedPostsPreference"/>.</summary>
public sealed class ViewedFeedApi : IntegrationApiFactory
{
    public ViewedFeedApi(PostgresFixture postgres, RedisFixture redis)
        : base(postgres, redis) => WithModule(services =>
        {
            services.AddTestAuthentication();
            services.AddSingleton<FakeViewedPostsPreference>();
            services.AddSingleton<IViewedPostsPreference>(sp => sp.GetRequiredService<FakeViewedPostsPreference>());
        });

    public FakeViewedPostsPreference Preference => Services.GetRequiredService<FakeViewedPostsPreference>();
}

/// <summary>
/// E08-10 (FR-FEED, ADR-0195): opening a post's page keeps it in the reader's history; <c>/api/v1/feeds/viewed</c> shows
/// it to the reader alone, the latest opening first, and <c>DELETE</c> clears it without touching the view count. A
/// reader who hides viewed posts does not see the opened ones in «Свежее» (after the shared cache, the editorial pin
/// included) and «Моя лента»; another reader, and the same reader with hiding off, still do. Openings older than the
/// lifetime are erased.
/// </summary>
public sealed class ViewedFeedApiTests(ViewedFeedApi api) : IClassFixture<ViewedFeedApi>, IAsyncLifetime
{
    private const string _chrome =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36";

    private HttpClient _client = null!;
    private Guid _reader;
    private Guid _other;
    private Guid _author;
    private Subsite _blog = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        var now = api.Time.GetUtcNow();
        _reader = Guid.CreateVersion7(now);
        _other = Guid.CreateVersion7(now.AddSeconds(1));
        _author = Guid.CreateVersion7(now.AddSeconds(2));
        _blog = Subsite.CreatePersonal(_author, now);
        await api.SaveAsync<BlogsDbContext>(_blog);
        await api.SaveAsync<BlogsDbContext>(Subscription.Create(_reader, _blog.Id, now));
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task OpenedPostsAreTheReadersHistoryLatestOpeningFirstPageByPage()
    {
        var first = await SaveAsync();
        var second = await SaveAsync();
        var third = await SaveAsync();
        await OpenAsync(first, _reader);
        await OpenAsync(second, _reader);
        await OpenAsync(third, _reader);
        // Opening again moves the post up, even on the same day.
        await OpenAsync(first, _reader);

        var (page, cursor) = await ViewedAsync(_reader, "?limit=2");
        Assert.Equal([first, third], page);
        var (rest, end) = await ViewedAsync(_reader, $"?limit=2&cursor={Uri.EscapeDataString(cursor!)}");
        Assert.Equal([second], rest);
        Assert.Null(end);
    }

    [Fact]
    public async Task HistoryIsTheOwnersOnly()
    {
        var post = await SaveAsync();
        await OpenAsync(post, _reader);
        await OpenAsync(post, account: null);

        Assert.Empty((await ViewedAsync(_other)).Items);
        using var guest = await SendAsync(HttpMethod.Get, "/api/v1/feeds/viewed", account: null);
        Assert.Equal(HttpStatusCode.Unauthorized, guest.StatusCode);
        using var guestClear = await SendAsync(HttpMethod.Delete, "/api/v1/feeds/viewed", account: null);
        Assert.Equal(HttpStatusCode.Unauthorized, guestClear.StatusCode);
        // Another reader's clearing clears only their own history.
        using var otherClear = await SendAsync(HttpMethod.Delete, "/api/v1/feeds/viewed", _other);
        Assert.Equal(HttpStatusCode.NoContent, otherClear.StatusCode);
        Assert.Equal([post], (await ViewedAsync(_reader)).Items);
    }

    [Fact]
    public async Task ClearingEmptiesTheHistoryAndKeepsTheViewCount()
    {
        var post = await SaveAsync();
        await OpenAsync(post, _reader);

        using var cleared = await SendAsync(HttpMethod.Delete, "/api/v1/feeds/viewed", _reader);

        Assert.Equal(HttpStatusCode.NoContent, cleared.StatusCode);
        Assert.Empty((await ViewedAsync(_reader)).Items);
        await api.Services.GetRequiredService<ViewFlusher>().FlushAsync(Ct);
        await using var scope = api.Services.CreateAsyncScope();
        Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<PostsDbContext>().Posts
            .Where(p => p.Id == post).Select(p => p.ViewCount).SingleAsync(Ct));
    }

    [Fact]
    public async Task APostNoLongerPublishedLeavesTheHistoryFeed()
    {
        var kept = await SaveAsync();
        var deleted = await SaveAsync();
        await OpenAsync(kept, _reader);
        await OpenAsync(deleted, _reader);
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PostsDbContext>();
            (await db.Posts.SingleAsync(p => p.Id == deleted, Ct)).Delete(api.Time.GetUtcNow());
            await db.SaveChangesAsync(Ct);
        }

        Assert.Equal([kept], (await ViewedAsync(_reader)).Items);
    }

    [Theory]
    [InlineData("/api/v1/feeds/fresh")]
    [InlineData("/api/v1/feeds/my")]
    public async Task HidingLeavesTheOpenedPostsOutOfTheReadersFeedOnly(string feed)
    {
        var opened = await SaveAsync();
        var unread = await SaveAsync();
        await OpenAsync(opened, _reader);
        api.Preference.Hide(_other);

        // With hiding off the opened post stays. In «Свежее» a guest fills the shared cache first, and another reader
        // who hides viewed posts but never opened this one still sees it.
        if (feed.EndsWith("/fresh", StringComparison.Ordinal))
        {
            Assert.Equal([unread, opened], await FeedAsync(feed, account: null));
            Assert.Equal([unread, opened], await FeedAsync(feed, _other));
        }

        Assert.Equal([unread, opened], await FeedAsync(feed, _reader));

        api.Preference.Hide(_reader);
        Assert.Equal([unread], await FeedAsync(feed, _reader));

        // Clearing the history brings the post back.
        (await SendAsync(HttpMethod.Delete, "/api/v1/feeds/viewed", _reader)).Dispose();
        Assert.Equal([unread, opened], await FeedAsync(feed, _reader));
    }

    [Fact]
    public async Task ThePinnedPostGoesOnceOpened()
    {
        var pinned = await SaveAsync();
        var newer = await SaveAsync();
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PostsDbContext>();
            (await db.Posts.SingleAsync(p => p.Id == pinned, Ct)).PinOnHome(api.Time.GetUtcNow());
            await db.SaveChangesAsync(Ct);
        }

        api.Preference.Hide(_reader);
        Assert.Equal([pinned, newer], await FeedAsync("/api/v1/feeds/fresh", _reader));

        await OpenAsync(pinned, _reader);
        Assert.Equal([newer], await FeedAsync("/api/v1/feeds/fresh", _reader));
    }

    [Fact]
    public async Task OpeningsOlderThanTheLifetimeAreErased()
    {
        var old = await SaveAsync();
        await OpenAsync(old, _reader);
        api.Time.Advance(ViewedHistory.Lifetime + TimeSpan.FromDays(1));
        var recent = await SaveAsync();
        await OpenAsync(recent, _reader);

        // The hourly purge may already have run on the advanced clock; purging again is harmless.
        await using (var scope = api.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<ViewedHistory>().PurgeAsync(Ct);
        }

        Assert.Equal([recent], (await ViewedAsync(_reader)).Items);
    }

    private async Task<Guid> SaveAsync()
    {
        api.Time.Advance(TimeSpan.FromMinutes(1));
        var post = Post.CreateDraft(_author, _blog.Id, "Заголовок", PostFactory.Body("Текст."), api.Time.GetUtcNow());
        post.Publish(api.Time.GetUtcNow());
        await api.SaveAsync<PostsDbContext>(post);
        return post.Id;
    }

    private async Task OpenAsync(Guid post, Guid? account)
    {
        api.Time.Advance(TimeSpan.FromSeconds(1));
        using var response = await SendAsync(HttpMethod.Post, $"/api/v1/posts/{post}/open", account);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private async Task<List<Guid>> FeedAsync(string feed, Guid? account) => (await PageAsync(feed, account)).Items;

    private Task<(List<Guid> Items, string? Cursor)> ViewedAsync(Guid reader, string query = "") =>
        PageAsync($"/api/v1/feeds/viewed{query}", reader);

    private async Task<(List<Guid> Items, string? Cursor)> PageAsync(string path, Guid? account)
    {
        using var response = await SendAsync(HttpMethod.Get, path, account);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var page = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        var next = page.GetProperty("nextCursor");
        return ([.. page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("post").GetProperty("id").GetGuid())],
            next.ValueKind == JsonValueKind.Null ? null : next.GetString());
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, Guid? account)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.TryAddWithoutValidation("User-Agent", _chrome);
        if (account is { } id)
        {
            request.As(id.ToString("D"));
        }

        return await _client.SendAsync(request, Ct);
    }
}
