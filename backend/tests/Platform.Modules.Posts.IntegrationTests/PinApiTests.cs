using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Platform.Modules.Blogs;
using Platform.Testing.Api;

namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>
/// E04-07 (FR-PROFILE, ADR-0126): <c>/api/v1/posts/{id}/pin</c> — the author pins their published post, it leads the
/// first page of their blog's feed marked <c>pinned</c> and is not repeated below; pinning another post unpins it; the
/// rights and the refusals.
/// </summary>
public sealed class PinApiTests(PostsApi api) : IClassFixture<PostsApi>, IAsyncLifetime
{
    private HttpClient _client = null!;
    private Guid _author;
    private Guid _stranger;
    private Subsite _blog = null!;
    private Subsite _topic = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        var now = api.Time.GetUtcNow();
        _author = Guid.CreateVersion7(now);
        _stranger = Guid.CreateVersion7(now.AddSeconds(1));
        _blog = Subsite.CreatePersonal(_author, now);
        _topic = Subsite.CreateTopic("Закрепы", $"pins{_author.ToString("N")[..8]}", _stranger, now);
        await api.SaveAsync<BlogsDbContext>(_blog, _topic);
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task PinnedPostLeadsTheBlogFeedMarkedAndAnotherPinReplacesIt()
    {
        var older = await SavePostAsync(_blog.Id);
        var newer = await SavePostAsync(_blog.Id);

        using var pin = await SendAsync(HttpMethod.Put, $"/api/v1/posts/{older}/pin", _author);
        Assert.Equal(HttpStatusCode.OK, pin.StatusCode);
        Assert.NotEqual(JsonValueKind.Null,
            (await pin.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("pinnedAt").ValueKind);

        var items = await ItemsAsync($"/api/v1/feeds/blogs/{_blog.Id}");
        Assert.Equal([older, newer], items.Select(IdOf));
        Assert.Equal([true, false], items.Select(i => i.GetProperty("pinned").GetBoolean()));

        // The fresh feed shows the post as any other.
        Assert.All(await ItemsAsync("/api/v1/feeds/fresh"), i => Assert.False(i.GetProperty("pinned").GetBoolean()));

        using var other = await SendAsync(HttpMethod.Put, $"/api/v1/posts/{newer}/pin", _author);
        Assert.Equal(HttpStatusCode.OK, other.StatusCode);
        items = await ItemsAsync($"/api/v1/feeds/blogs/{_blog.Id}");
        Assert.Equal([newer, older], items.Select(IdOf));
        Assert.Equal([true, false], items.Select(i => i.GetProperty("pinned").GetBoolean()));

        using var unpin = await SendAsync(HttpMethod.Delete, $"/api/v1/posts/{newer}/pin", _author);
        Assert.Equal(HttpStatusCode.OK, unpin.StatusCode);
        Assert.Equal(JsonValueKind.Null,
            (await unpin.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("pinnedAt").ValueKind);
        items = await ItemsAsync($"/api/v1/feeds/blogs/{_blog.Id}");
        Assert.Equal([newer, older], items.Select(IdOf));
        Assert.All(items, i => Assert.False(i.GetProperty("pinned").GetBoolean()));
    }

    [Fact]
    public async Task PinnedPostIsNotRepeatedOnTheNextPages()
    {
        var pinned = await SavePostAsync(_blog.Id);
        var middle = await SavePostAsync(_blog.Id);
        var newest = await SavePostAsync(_blog.Id);
        using var pin = await SendAsync(HttpMethod.Put, $"/api/v1/posts/{pinned}/pin", _author);

        using var first = await SendAsync(HttpMethod.Get, $"/api/v1/feeds/blogs/{_blog.Id}?limit=1", account: null);
        var page = await first.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal([pinned, newest], page.GetProperty("items").EnumerateArray().Select(IdOf));
        var cursor = page.GetProperty("nextCursor").GetString();

        using var second = await SendAsync(
            HttpMethod.Get, $"/api/v1/feeds/blogs/{_blog.Id}?limit=1&cursor={Uri.EscapeDataString(cursor!)}", account: null);
        page = await second.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal([middle], page.GetProperty("items").EnumerateArray().Select(IdOf));
        Assert.Equal(JsonValueKind.Null, page.GetProperty("nextCursor").ValueKind);
    }

    [Fact]
    public async Task OnlyTheAuthorPinsTheirPublishedPostInTheirOwnBlog()
    {
        var post = await SavePostAsync(_blog.Id);
        var draft = await SavePostAsync(_blog.Id, publish: false);
        var inTopic = await SavePostAsync(_topic.Id);

        using var guest = await SendAsync(HttpMethod.Put, $"/api/v1/posts/{post}/pin", account: null);
        using var stranger = await SendAsync(HttpMethod.Put, $"/api/v1/posts/{post}/pin", _stranger);
        using var strangerUnpin = await SendAsync(HttpMethod.Delete, $"/api/v1/posts/{post}/pin", _stranger);
        using var ofDraft = await SendAsync(HttpMethod.Put, $"/api/v1/posts/{draft}/pin", _author);
        using var draftOfStranger = await SendAsync(HttpMethod.Put, $"/api/v1/posts/{draft}/pin", _stranger);
        using var topic = await SendAsync(HttpMethod.Put, $"/api/v1/posts/{inTopic}/pin", _author);
        using var missing = await SendAsync(HttpMethod.Put, $"/api/v1/posts/{Guid.NewGuid()}/pin", _author);

        Assert.Equal(HttpStatusCode.Unauthorized, guest.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, stranger.StatusCode);
        Assert.Equal(PostEndpoints.NotAuthorCode, await CodeOf(stranger));
        Assert.Equal(HttpStatusCode.Forbidden, strangerUnpin.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, ofDraft.StatusCode);
        Assert.Equal(PinEndpoints.NotPublishedCode, await CodeOf(ofDraft));
        Assert.Equal(HttpStatusCode.NotFound, draftOfStranger.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, topic.StatusCode);
        Assert.Equal(PinEndpoints.NotOwnBlogCode, await CodeOf(topic));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.All(await ItemsAsync($"/api/v1/feeds/blogs/{_blog.Id}"),
            i => Assert.False(i.GetProperty("pinned").GetBoolean()));
    }

    private static Guid IdOf(JsonElement item) => item.GetProperty("post").GetProperty("id").GetGuid();

    private async Task<List<JsonElement>> ItemsAsync(string path)
    {
        using var response = await SendAsync(HttpMethod.Get, path, account: null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return [.. (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("items").EnumerateArray()];
    }

    private async Task<Guid> SavePostAsync(Guid blog, bool publish = true)
    {
        var post = Post.CreateDraft(_author, blog, "Заголовок", PostFactory.Body("Текст."), api.Time.GetUtcNow());
        if (publish)
        {
            post.Publish(api.Time.GetUtcNow());
        }

        await api.SaveAsync<PostsDbContext>(post);
        api.Time.Advance(TimeSpan.FromMinutes(1));
        return post.Id;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, Guid? account)
    {
        using var request = new HttpRequestMessage(method, path);
        if (account is { } id)
        {
            request.As(id.ToString("D"));
        }

        return await _client.SendAsync(request, Ct);
    }

    private static async Task<string?> CodeOf(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("code").GetString();
}
