using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Platform.Modules.Blogs;
using Platform.Testing.Api;

namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>
/// E04-07 (FR-PROFILE, ADR-0126): <c>/api/v1/posts/{id}/pin</c> — the author pins their published post, it leads the
/// first page of their blog's feed marked <c>pinned</c> and is not repeated below; pinning another post unpins it; the
/// rights and the refusals. Part of the blog feed's tests: the test assembly has a Redis database per class, and only 15.
/// </summary>
public sealed partial class BlogFeedApiTests
{
    [Fact]
    public async Task PinnedPostLeadsTheBlogFeedMarkedAndAnotherPinReplacesIt()
    {
        var blog = await PersonalBlogAsync();
        var older = await SavePinPostAsync(blog.Id);
        var newer = await SavePinPostAsync(blog.Id);

        using var pin = await SendAsync(HttpMethod.Put, $"/api/v1/posts/{older}/pin", _author);
        Assert.Equal(HttpStatusCode.OK, pin.StatusCode);
        Assert.NotEqual(JsonValueKind.Null,
            (await pin.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("pinnedAt").ValueKind);

        var items = await ItemsAsync($"/api/v1/feeds/blogs/{blog.Id}");
        Assert.Equal([older, newer], items.Select(IdOf));
        Assert.Equal([true, false], items.Select(i => i.GetProperty("pinned").GetBoolean()));

        // The fresh feed shows the post as any other.
        Assert.All(await ItemsAsync("/api/v1/feeds/fresh"), i => Assert.False(i.GetProperty("pinned").GetBoolean()));

        using var other = await SendAsync(HttpMethod.Put, $"/api/v1/posts/{newer}/pin", _author);
        Assert.Equal(HttpStatusCode.OK, other.StatusCode);
        items = await ItemsAsync($"/api/v1/feeds/blogs/{blog.Id}");
        Assert.Equal([newer, older], items.Select(IdOf));
        Assert.Equal([true, false], items.Select(i => i.GetProperty("pinned").GetBoolean()));

        using var unpin = await SendAsync(HttpMethod.Delete, $"/api/v1/posts/{newer}/pin", _author);
        Assert.Equal(HttpStatusCode.OK, unpin.StatusCode);
        Assert.Equal(JsonValueKind.Null,
            (await unpin.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("pinnedAt").ValueKind);
        items = await ItemsAsync($"/api/v1/feeds/blogs/{blog.Id}");
        Assert.Equal([newer, older], items.Select(IdOf));
        Assert.All(items, i => Assert.False(i.GetProperty("pinned").GetBoolean()));
    }

    [Fact]
    public async Task PinnedPostIsNotRepeatedOnTheNextPages()
    {
        var blog = await PersonalBlogAsync();
        var pinned = await SavePinPostAsync(blog.Id);
        var middle = await SavePinPostAsync(blog.Id);
        var newest = await SavePinPostAsync(blog.Id);
        using var pin = await SendAsync(HttpMethod.Put, $"/api/v1/posts/{pinned}/pin", _author);

        using var first = await SendAsync(HttpMethod.Get, $"/api/v1/feeds/blogs/{blog.Id}?limit=1", account: null);
        var page = await first.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal([pinned, newest], page.GetProperty("items").EnumerateArray().Select(IdOf));
        var cursor = page.GetProperty("nextCursor").GetString();

        using var second = await SendAsync(
            HttpMethod.Get, $"/api/v1/feeds/blogs/{blog.Id}?limit=1&cursor={Uri.EscapeDataString(cursor!)}", account: null);
        page = await second.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal([middle], page.GetProperty("items").EnumerateArray().Select(IdOf));
        Assert.Equal(JsonValueKind.Null, page.GetProperty("nextCursor").ValueKind);
    }

    [Fact]
    public async Task OnlyTheAuthorPinsTheirPublishedPostInTheirOwnBlog()
    {
        var blog = await PersonalBlogAsync();
        var stranger = Guid.CreateVersion7(api.Time.GetUtcNow().AddSeconds(5));
        var post = await SavePinPostAsync(blog.Id);
        var draft = await SavePinPostAsync(blog.Id, publish: false);
        var inTopic = await SavePinPostAsync(_topic.Id);

        using var guest = await SendAsync(HttpMethod.Put, $"/api/v1/posts/{post}/pin", account: null);
        using var other = await SendAsync(HttpMethod.Put, $"/api/v1/posts/{post}/pin", stranger);
        using var otherUnpin = await SendAsync(HttpMethod.Delete, $"/api/v1/posts/{post}/pin", stranger);
        using var ofDraft = await SendAsync(HttpMethod.Put, $"/api/v1/posts/{draft}/pin", _author);
        using var draftOfOther = await SendAsync(HttpMethod.Put, $"/api/v1/posts/{draft}/pin", stranger);
        using var topic = await SendAsync(HttpMethod.Put, $"/api/v1/posts/{inTopic}/pin", _author);
        using var missing = await SendAsync(HttpMethod.Put, $"/api/v1/posts/{Guid.NewGuid()}/pin", _author);

        Assert.Equal(HttpStatusCode.Unauthorized, guest.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, other.StatusCode);
        Assert.Equal(PostEndpoints.NotAuthorCode, await CodeOf(other));
        Assert.Equal(HttpStatusCode.Forbidden, otherUnpin.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, ofDraft.StatusCode);
        Assert.Equal(PinEndpoints.NotPublishedCode, await CodeOf(ofDraft));
        Assert.Equal(HttpStatusCode.NotFound, draftOfOther.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, topic.StatusCode);
        Assert.Equal(PinEndpoints.NotOwnBlogCode, await CodeOf(topic));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.All(await ItemsAsync($"/api/v1/feeds/blogs/{blog.Id}"),
            i => Assert.False(i.GetProperty("pinned").GetBoolean()));
    }

    private static Guid IdOf(JsonElement item) => item.GetProperty("post").GetProperty("id").GetGuid();

    private async Task<Subsite> PersonalBlogAsync()
    {
        var blog = Subsite.CreatePersonal(_author, api.Time.GetUtcNow());
        await api.SaveAsync<BlogsDbContext>(blog);
        return blog;
    }

    private async Task<List<JsonElement>> ItemsAsync(string path)
    {
        using var response = await SendAsync(HttpMethod.Get, path, account: null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return [.. (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("items").EnumerateArray()];
    }

    private async Task<Guid> SavePinPostAsync(Guid blog, bool publish = true)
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
}
