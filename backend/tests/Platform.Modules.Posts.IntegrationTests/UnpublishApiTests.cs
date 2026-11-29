using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using MassTransit;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Blogs;
using Platform.Modules.Identity;
using Platform.Modules.Posts.Contracts;
using Platform.Testing.Api;

namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>
/// E07-08 (FR-POST, ADR-0155): <c>POST /api/v1/posts/{id}/unpublish</c> — the author takes the published post off: its
/// address answers 410 to guests and other readers, it leaves the feeds (the cached pages go at once), search and the
/// bookmarks, and it is in «Черновики» again; publishing it again keeps its id, its address and its first date and
/// notifies no one twice.
/// </summary>
public sealed class UnpublishApiTests(PostsApi api) : IClassFixture<PostsApi>, IAsyncLifetime
{
    private HttpClient _client = null!;
    private Guid _author;
    private Guid _stranger;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        _author = await SaveConfirmedAccountAsync(1, "unpublish-author@example.com");
        _stranger = await SaveConfirmedAccountAsync(2, "unpublish-stranger@example.com");
        var now = api.Time.GetUtcNow();
        await api.SaveAsync<BlogsDbContext>(Subsite.CreatePersonal(_author, now), Subsite.CreatePersonal(_stranger, now));
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task UnpublishedPostIsGoneForOthersAndADraftForItsAuthor()
    {
        var id = await PublishedAsync("Про котов");
        var publishedAt = (await ReadAsync(id, _author)).GetProperty("publishedAt").GetDateTimeOffset();
        Assert.Contains(id, await FreshFeedAsync());
        api.Time.Advance(TimeSpan.FromMinutes(5));

        using var response = await SendAsync(HttpMethod.Post, $"/api/v1/posts/{id}/unpublish", _author);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var post = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("draft", post.GetProperty("status").GetString());
        Assert.Equal(publishedAt, post.GetProperty("publishedAt").GetDateTimeOffset());

        foreach (var reader in new Guid?[] { null, _stranger })
        {
            using var gone = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{id}", reader);
            Assert.Equal(HttpStatusCode.Gone, gone.StatusCode);
            Assert.Equal(PostEndpoints.PostUnpublishedCode, await CodeOf(gone));
        }

        Assert.Equal("draft", (await ReadAsync(id, _author)).GetProperty("status").GetString());
        // The cached page of the feed went at once.
        Assert.DoesNotContain(id, await FreshFeedAsync());

        using var drafts = await SendAsync(HttpMethod.Get, "/api/v1/posts/drafts", _author);
        var draft = Assert.Single((await drafts.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("items")
            .EnumerateArray(), d => d.GetProperty("id").GetGuid() == id);
        Assert.Equal(publishedAt, draft.GetProperty("publishedAt").GetDateTimeOffset());
    }

    [Fact]
    public async Task PublishingAgainKeepsTheAddressAndNotifiesNoOneTwice()
    {
        var published = new ConcurrentQueue<PostPublished>();
        var changed = new ConcurrentQueue<PostChanged>();
        var endpoint = api.Services.GetRequiredService<IReceiveEndpointConnector>().ConnectReceiveEndpoint(
            $"posts-tests-unpublish-{Guid.NewGuid():N}",
            (_, e) =>
            {
                e.Handler<PostPublished>(c =>
                {
                    published.Enqueue(c.Message);
                    return Task.CompletedTask;
                });
                e.Handler<PostChanged>(c =>
                {
                    changed.Enqueue(c.Message);
                    return Task.CompletedTask;
                });
            });
        await endpoint.Ready;
        try
        {
            var id = await PublishedAsync("Про котов");
            var first = await ReadAsync(id, null);
            (await SendAsync(HttpMethod.Post, $"/api/v1/posts/{id}/unpublish", _author)).Dispose();
            api.Time.Advance(TimeSpan.FromHours(1));

            using var again = await SendAsync(HttpMethod.Post, $"/api/v1/posts/{id}/publish", _author);

            Assert.Equal(HttpStatusCode.OK, again.StatusCode);
            var post = await again.Content.ReadFromJsonAsync<JsonElement>(Ct);
            Assert.Equal("published", post.GetProperty("status").GetString());
            Assert.Equal(id, post.GetProperty("id").GetGuid());
            Assert.Equal(first.GetProperty("slug").GetString(), post.GetProperty("slug").GetString());
            Assert.Equal(first.GetProperty("blogId").GetGuid(), post.GetProperty("blogId").GetGuid());
            Assert.Equal(
                first.GetProperty("publishedAt").GetDateTimeOffset(), post.GetProperty("publishedAt").GetDateTimeOffset());
            using var read = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{id}", null);
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
            Assert.Contains(id, await FreshFeedAsync());

            // Publishing, taking off and publishing again each tell search; only the first publishing is announced.
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (changed.Count(e => e.PostId == id) < 3)
            {
                Assert.True(DateTime.UtcNow < deadline, "PostChanged was not published three times in 30s");
                await Task.Delay(100, Ct);
            }

            await Task.Delay(500, Ct);
            Assert.Single(published, e => e.PostId == id);
        }
        finally
        {
            await endpoint.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task OnlyTheAuthorTakesOffAPublishedPost()
    {
        var id = await PublishedAsync("Про котов");
        var draft = await CreateAsync("Черновик");

        using (var guest = await SendAsync(HttpMethod.Post, $"/api/v1/posts/{id}/unpublish", null))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, guest.StatusCode);
        }

        using (var stranger = await SendAsync(HttpMethod.Post, $"/api/v1/posts/{id}/unpublish", _stranger))
        {
            Assert.Equal(HttpStatusCode.Forbidden, stranger.StatusCode);
            Assert.Equal(PostEndpoints.NotAuthorCode, await CodeOf(stranger));
        }

        using (var never = await SendAsync(HttpMethod.Post, $"/api/v1/posts/{draft}/unpublish", _author))
        {
            Assert.Equal(HttpStatusCode.Conflict, never.StatusCode);
            Assert.Equal(PostEndpoints.NotPublishedCode, await CodeOf(never));
        }

        using (var missing = await SendAsync(HttpMethod.Post, $"/api/v1/posts/{Guid.NewGuid()}/unpublish", _author))
        {
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }

        // Taking off a post that is already off gives it as it is.
        (await SendAsync(HttpMethod.Post, $"/api/v1/posts/{id}/unpublish", _author)).Dispose();
        using var twice = await SendAsync(HttpMethod.Post, $"/api/v1/posts/{id}/unpublish", _author);
        Assert.Equal(HttpStatusCode.OK, twice.StatusCode);
        Assert.Equal("draft", (await twice.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task RepostIsNotTakenOffAndHidesWhileItsOriginalIsOff()
    {
        var original = await PublishedAsync("Про котов");
        using var reposted = await SendAsync(
            HttpMethod.Post, $"/api/v1/posts/{original}/reposts", _stranger, JsonSerializer.Serialize(new { text = "Смотрите" }));
        Assert.Equal(HttpStatusCode.Created, reposted.StatusCode);
        var repost = (await reposted.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();

        using (var refused = await SendAsync(HttpMethod.Post, $"/api/v1/posts/{repost}/unpublish", _stranger))
        {
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            Assert.Equal(PostEndpoints.RepostNotEditableCode, await CodeOf(refused));
        }

        (await SendAsync(HttpMethod.Post, $"/api/v1/posts/{original}/unpublish", _author)).Dispose();
        using (var hidden = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{repost}", null))
        {
            Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        }

        (await SendAsync(HttpMethod.Post, $"/api/v1/posts/{original}/publish", _author)).Dispose();
        using var shown = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{repost}", null);
        Assert.Equal(HttpStatusCode.OK, shown.StatusCode);
    }

    private async Task<Guid> SaveConfirmedAccountAsync(int number, string email)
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

    private async Task<Guid> CreateAsync(string title)
    {
        var input = $$"""{"blogId": null, "title": {{JsonSerializer.Serialize(title)}}, "body": {{PostFactory.Body("Текст.")}}}""";
        using var response = await SendAsync(HttpMethod.Post, "/api/v1/posts", _author, input);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
    }

    private async Task<Guid> PublishedAsync(string title)
    {
        var id = await CreateAsync(title);
        using var response = await SendAsync(HttpMethod.Post, $"/api/v1/posts/{id}/publish", _author);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return id;
    }

    private async Task<JsonElement> ReadAsync(Guid id, Guid? account)
    {
        using var response = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{id}", account);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private async Task<List<Guid>> FreshFeedAsync() =>
        [.. (await _client.GetFromJsonAsync<JsonElement>("/api/v1/feeds/fresh?limit=50", Ct)).GetProperty("items")
            .EnumerateArray().Select(i => i.GetProperty("post").GetProperty("id").GetGuid())];

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, Guid? account, string? content = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (content is not null)
        {
            request.Content = new StringContent(content, Encoding.UTF8, "application/json");
        }

        if (account is { } id)
        {
            request.As(id.ToString("D"));
        }

        return await _client.SendAsync(request, Ct);
    }

    private static async Task<string?> CodeOf(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("code").GetString();
}
