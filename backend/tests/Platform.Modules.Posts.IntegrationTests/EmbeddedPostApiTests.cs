using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Blogs;
using Platform.Modules.Posts.Contracts;
using Platform.Testing.Api;

namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>
/// E05-20, ADR-0160: an <c>embeddedPost</c> block stores the post's id alone; the host post's view carries the card of
/// the embedded post as it is now for the reader — a deleted post has no card, an unpublished one is marked so, a
/// repost shows its original, and the post of an author the reader blocked or of a profile hidden from guests is a
/// placeholder, on the post's page and in the feeds after their cache.
/// </summary>
public sealed class EmbeddedPostApiTests(MyFeedApi api) : IClassFixture<MyFeedApi>, IAsyncLifetime
{
    private HttpClient _client = null!;
    private Guid _host;
    private Guid _author;
    private Guid _reader;
    private Subsite _authorBlog = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        var now = api.Time.GetUtcNow();
        _host = Guid.CreateVersion7(now);
        _author = Guid.CreateVersion7(now.AddSeconds(1));
        _reader = Guid.CreateVersion7(now.AddSeconds(2));
        _authorBlog = Subsite.CreatePersonal(_author, now);
        _authorBlog.Rename("Анна");
        _authorBlog.SetNickname($"anna{_author.ToString("N")[..8]}");
        await api.SaveAsync<BlogsDbContext>(_authorBlog, Subsite.CreatePersonal(_host, now));
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task BlockKeepsTheIdAloneAndTheViewCarriesTheCardAsItIsNow()
    {
        var embedded = await PublishAsync(_author, "Про котов", PostFactory.Body("Коты спят 16 часов в сутки."));
        using var created = await SendAsync(
            HttpMethod.Post,
            "/api/v1/posts",
            $$"""{"blogId": null, "title": "Хост", "body": {{Body(embedded.Id.ToString("D").ToUpperInvariant())}}}""",
            _host);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var draft = await created.Content.ReadFromJsonAsync<JsonElement>(Ct);
        var data = draft.GetProperty("body").GetProperty("blocks")[0].GetProperty("data");
        Assert.Equal([("post", embedded.Id.ToString("D"))], data.EnumerateObject().Select(p => (p.Name, p.Value.GetString())));

        var card = CardOf(await ReadAsync(draft.GetProperty("id").GetGuid(), _host), embedded.Id);
        Assert.Equal("shown", card.GetProperty("state").GetString());
        Assert.Equal(embedded.Id, card.GetProperty("id").GetGuid());
        Assert.Equal("Про котов", card.GetProperty("title").GetString());
        Assert.Equal("Коты спят 16 часов в сутки.", card.GetProperty("excerpt").GetString());
        Assert.Equal("Анна", card.GetProperty("author").GetProperty("name").GetString());
        Assert.Equal(_authorBlog.Id, card.GetProperty("blog").GetProperty("id").GetGuid());
        Assert.Equal(JsonValueKind.Null, card.GetProperty("image").ValueKind);

        // The card is read anew: the post holds no copy of it.
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PostsDbContext>();
            var row = await db.Posts.FindAsync([embedded.Id], Ct);
            row!.Edit(row.BlogId, "Про собак", row.Body, api.Time.GetUtcNow());
            await db.SaveChangesAsync(Ct);
        }

        Assert.Equal("Про собак",
            CardOf(await ReadAsync(draft.GetProperty("id").GetGuid(), _host), embedded.Id).GetProperty("title").GetString());
    }

    [Fact]
    public async Task DeletedPostHasNoCardAndUnpublishedOneIsMarked()
    {
        var deleted = await PublishAsync(_author, "Удалённый");
        var unpublished = await PublishAsync(_author, "Снятый");
        var unknown = Guid.CreateVersion7();
        var host = await PublishAsync(_host, "Хост", Body(deleted.Id, unpublished.Id, unknown));
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PostsDbContext>();
            (await db.Posts.FindAsync([deleted.Id], Ct))!.Delete(api.Time.GetUtcNow());
            (await db.Posts.FindAsync([unpublished.Id], Ct))!.Unpublish(api.Time.GetUtcNow());
            await db.SaveChangesAsync(Ct);
        }

        var cards = (await ReadAsync(host.Id, _reader)).GetProperty("embeddedPosts");

        Assert.Equal([unpublished.Id.ToString()], cards.EnumerateObject().Select(c => c.Name));
        var card = cards.GetProperty(unpublished.Id.ToString());
        Assert.Equal("unpublished", card.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, card.GetProperty("title").ValueKind);
    }

    [Fact]
    public async Task RepostShowsItsOriginal()
    {
        var original = await PublishAsync(_author, "Оригинал");
        api.Time.Advance(TimeSpan.FromMinutes(1));
        var repost = Post.CreateRepost(_reader, Guid.CreateVersion7(), original.Id, "Смотрите", api.Time.GetUtcNow());
        await api.SaveAsync<PostsDbContext>(repost);
        var host = await PublishAsync(_host, "Хост", Body(repost.Id));

        var card = CardOf(await ReadAsync(host.Id, null), repost.Id);

        Assert.Equal(original.Id, card.GetProperty("id").GetGuid());
        Assert.Equal("Оригинал", card.GetProperty("title").GetString());
    }

    [Fact]
    public async Task BlockedAuthorsPostIsAPlaceholderOnThePageAndInTheFeed()
    {
        var embedded = await PublishAsync(_author, "Про котов");
        var host = await PublishAsync(_host, "Хост", Body(embedded.Id));
        api.Exclusions.Set(_reader, new FeedExclusions([], [], [_author]));

        // A guest fills the feed's cache first: the reader's copy is changed after it.
        Assert.Equal("shown", CardOf(ItemOf(await FeedAsync(null), host.Id), embedded.Id).GetProperty("state").GetString());
        var inFeed = CardOf(ItemOf(await FeedAsync(_reader), host.Id), embedded.Id);
        var onPage = CardOf(await ReadAsync(host.Id, _reader), embedded.Id);

        Assert.Equal(("hidden", "hidden"), (inFeed.GetProperty("state").GetString(), onPage.GetProperty("state").GetString()));
        Assert.Equal(JsonValueKind.Null, onPage.GetProperty("title").ValueKind);
        Assert.Equal("shown", CardOf(await ReadAsync(host.Id, null), embedded.Id).GetProperty("state").GetString());
    }

    [Fact]
    public async Task PostOfAProfileHiddenFromGuestsIsAPlaceholderForAGuestOnly()
    {
        var embedded = await PublishAsync(_author, "Про котов");
        var host = await PublishAsync(_host, "Хост", Body(embedded.Id));
        using (var request = new HttpRequestMessage(HttpMethod.Put, "/api/v1/profiles/me/privacy")
        {
            Content = JsonContent.Create(new { hiddenProfile = true, showPostsToEveryone = false }),
        })
        {
            request.As(_author.ToString("D"));
            using var response = await _client.SendAsync(request, Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        Assert.Equal("hidden", CardOf(await ReadAsync(host.Id, null), embedded.Id).GetProperty("state").GetString());
        Assert.Equal("shown", CardOf(await ReadAsync(host.Id, _reader), embedded.Id).GetProperty("state").GetString());
    }

    [Fact]
    public async Task BlockNeedsAnId()
    {
        using var response = await SendAsync(
            HttpMethod.Post, "/api/v1/posts", $$"""{"blogId": null, "title": "Хост", "body": {{Body("не-id")}}}""", _host);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("errors");
        Assert.True(errors.TryGetProperty("body.blocks[0].data.post", out _), errors.ToString());
    }

    internal static string Body(params Guid[] posts) =>
        $$"""{"version": 1, "blocks": [{{string.Join(", ", posts.Select((p, i) => Block($"e{i}", p.ToString("D"))))}}]}""";

    private static string Body(string post) => $$"""{"version": 1, "blocks": [{{Block("e0", post)}}]}""";

    private static string Block(string id, string post) =>
        $$$"""{"id": "{{{id}}}", "type": "embeddedPost", "data": {"post": {{{JsonSerializer.Serialize(post)}}}}}""";

    private static JsonElement CardOf(JsonElement post, Guid embedded) =>
        post.GetProperty("embeddedPosts").GetProperty(embedded.ToString());

    private static JsonElement ItemOf(JsonElement items, Guid post) =>
        items.EnumerateArray().Single(i => i.GetProperty("post").GetProperty("id").GetGuid() == post).GetProperty("post");

    private async Task<Post> PublishAsync(Guid author, string title, string? body = null)
    {
        api.Time.Advance(TimeSpan.FromMinutes(1));
        var blog = author == _author ? _authorBlog.Id : Guid.CreateVersion7();
        var post = Post.CreateDraft(author, blog, title, body ?? PostFactory.Body("Текст."), api.Time.GetUtcNow());
        post.Publish(api.Time.GetUtcNow());
        await api.SaveAsync<PostsDbContext>(post);
        return post;
    }

    private async Task<JsonElement> ReadAsync(Guid id, Guid? account)
    {
        using var response = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{id}", null, account);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private async Task<JsonElement> FeedAsync(Guid? account)
    {
        using var response = await SendAsync(HttpMethod.Get, "/api/v1/feeds/fresh", null, account);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("items");
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? content, Guid? account)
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
}

/// <summary>E05-20, ADR-0160: the embedded posts of a feed page are read at once, whatever the page's size.</summary>
public sealed class EmbeddedPostQueryTests(FeedApi api) : IClassFixture<FeedApi>, IAsyncLifetime
{
    private HttpClient _client = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task PageOfManyPostsWithEmbedsCostsTheQueriesOfAPageOfOne()
    {
        var author = Guid.CreateVersion7(api.Time.GetUtcNow());
        var blog = Subsite.CreatePersonal(author, api.Time.GetUtcNow());
        await api.SaveAsync<BlogsDbContext>(blog);
        await PublishHostAsync(author, blog.Id);
        // What guests do not see (ADR-0128) is read once and then kept in the shared cache: not a cost of the page.
        using (var scope = api.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<Blogs.Contracts.IBlogDirectory>().GuestPrivacyAsync(Ct);
        }

        api.Commands.Reset();
        var one = await FeedAsync(limit: 1);
        var ofOne = api.Commands.Count;
        for (var i = 0; i < 5; i++)
        {
            await PublishHostAsync(author, blog.Id);
        }

        api.Commands.Reset();
        var many = await FeedAsync(limit: 6);
        var ofMany = api.Commands.Count;

        Assert.Equal(6, many.GetArrayLength());
        Assert.All(many.EnumerateArray(), item => Assert.Equal(2, item.GetProperty("post").GetProperty("embeddedPosts").EnumerateObject().Count()));
        Assert.Single(one.EnumerateArray());
        Assert.Equal(ofOne, ofMany);
    }

    // A host post with two embedded posts of its own, published a day earlier, so the newest posts are the hosts.
    private async Task PublishHostAsync(Guid author, Guid blog)
    {
        var embedded = new List<Guid>();
        for (var i = 0; i < 2; i++)
        {
            api.Time.Advance(TimeSpan.FromSeconds(1));
            var then = api.Time.GetUtcNow().AddDays(-1);
            var post = Post.CreateDraft(author, blog, $"Встроенный {i}", PostFactory.Body("Текст."), then);
            post.Publish(then);
            await api.SaveAsync<PostsDbContext>(post);
            embedded.Add(post.Id);
        }

        api.Time.Advance(TimeSpan.FromMinutes(1));
        var host = Post.CreateDraft(author, blog, "Хост", EmbeddedPostApiTests.Body([.. embedded]), api.Time.GetUtcNow());
        host.Publish(api.Time.GetUtcNow());
        await api.SaveAsync<PostsDbContext>(host);
    }

    private async Task<JsonElement> FeedAsync(int limit) =>
        (await _client.GetFromJsonAsync<JsonElement>($"/api/v1/feeds/fresh?limit={limit}", Ct)).GetProperty("items");
}
