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

/// <summary>E07-10 (ADR-0163): what a reply post may name and when it is set.</summary>
public sealed class ReplyPostRulesTests
{
    private static readonly DateTimeOffset _now = new(2026, 1, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid _author = Guid.CreateVersion7(_now);
    private static readonly Guid _blog = Guid.CreateVersion7(_now.AddSeconds(1));

    [Fact]
    public void DraftRepliesToAPostButNotToItselfAndARepostRepliesToNothing()
    {
        var original = Guid.CreateVersion7(_now.AddSeconds(2));
        var reply = Post.CreateDraft(_author, _blog, null, PostFactory.Body("Ответ."), _now);

        reply.ReplyTo(original);

        Assert.Equal(original, reply.ReplyToPostId);
        Assert.Throws<InvalidOperationException>(() => reply.ReplyTo(reply.Id));
        Assert.Throws<InvalidOperationException>(() => reply.ReplyTo(Guid.Empty));
        var repost = Post.CreateRepost(_author, _blog, original, null, _now);
        Assert.Throws<InvalidOperationException>(() => repost.ReplyTo(Guid.CreateVersion7(_now.AddSeconds(3))));
        Assert.Null(Post.CreateDraft(_author, _blog, null, PostFactory.Body("Пост."), _now).ReplyToPostId);
    }
}

/// <summary>
/// E07-10, ADR-0163: a reply post names a published post (a repost stands for its original) when it is created; its
/// view carries the original's card by the rules of an embedded post; its first publication announces
/// <see cref="PostReplied"/> once; <c>GET /posts/{id}/replies</c> lists the published replies without the reader's
/// exclusions; deleting or taking off the original leaves the reply with a placeholder card.
/// </summary>
public sealed class ReplyPostApiTests(MyFeedApi api) : IClassFixture<MyFeedApi>, IAsyncLifetime
{
    private readonly ConcurrentQueue<PostReplied> _events = new();
    private HttpClient _client = null!;
    private HostReceiveEndpointHandle _endpoint = null!;
    private Guid _author;
    private Guid _replier;
    private Subsite _authorBlog = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        _author = await SaveConfirmedAccountAsync(1, "author@example.com");
        _replier = await SaveConfirmedAccountAsync(2, "replier@example.com");
        var now = api.Time.GetUtcNow();
        _authorBlog = Subsite.CreatePersonal(_author, now);
        _authorBlog.Rename("Анна");
        await api.SaveAsync<BlogsDbContext>(_authorBlog, Subsite.CreatePersonal(_replier, now));
        _endpoint = api.Services.GetRequiredService<IReceiveEndpointConnector>().ConnectReceiveEndpoint(
            $"posts-tests-post-replied-{Guid.NewGuid():N}",
            (_, e) => e.Handler<PostReplied>(c =>
            {
                _events.Enqueue(c.Message);
                return Task.CompletedTask;
            }));
        await _endpoint.Ready;
    }

    public async ValueTask DisposeAsync()
    {
        await _endpoint.StopAsync(CancellationToken.None);
        _client.Dispose();
    }

    [Fact]
    public async Task ReplyNamesTheOriginalOfARepostAndCarriesItsCard()
    {
        var original = await PublishAsync(_author, "Про котов");
        var repost = Post.CreateRepost(_replier, Guid.CreateVersion7(), original.Id, null, api.Time.GetUtcNow());
        await api.SaveAsync<PostsDbContext>(repost);

        var reply = await CreateReplyAsync(repost.Id);

        Assert.Equal(original.Id, reply.GetProperty("replyToPostId").GetGuid());
        var card = reply.GetProperty("embeddedPosts").GetProperty(original.Id.ToString());
        Assert.Equal(("shown", "Про котов"), (card.GetProperty("state").GetString(), card.GetProperty("title").GetString()));
        Assert.Equal("Анна", card.GetProperty("author").GetProperty("name").GetString());

        // The target is set once: an edit keeps it.
        var id = reply.GetProperty("id").GetGuid();
        using (var edited = await SendAsync(
                   HttpMethod.Put, $"/api/v1/posts/{id}", Input("Другой текст.", replyTo: null), _replier))
        {
            Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
            Assert.Equal(original.Id, (await edited.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("replyToPostId").GetGuid());
        }
    }

    [Fact]
    public async Task ReplyNamesOnlyAPublishedPost()
    {
        api.Time.Advance(TimeSpan.FromMinutes(1));
        var draft = Post.CreateDraft(_author, _authorBlog.Id, "Черновик", PostFactory.Body("Текст."), api.Time.GetUtcNow());
        var deleted = await PublishAsync(_author, "Удалённый");
        await api.SaveAsync<PostsDbContext>(draft);
        await SaveChangedAsync(deleted.Id, p => p.Delete(api.Time.GetUtcNow()));

        foreach (var target in new[] { draft.Id, deleted.Id, Guid.CreateVersion7() })
        {
            using var response = await SendAsync(HttpMethod.Post, "/api/v1/posts", Input("Ответ.", target), _replier);

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var errors = (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("errors");
            Assert.True(errors.TryGetProperty("replyToPostId", out _), errors.ToString());
        }
    }

    [Fact]
    public async Task FirstPublicationAnnouncesTheReplyOnce()
    {
        var original = await PublishAsync(_author, "Оригинал");
        var id = (await CreateReplyAsync(original.Id)).GetProperty("id").GetGuid();

        (await SendAsync(HttpMethod.Post, $"/api/v1/posts/{id}/publish", null, _replier)).Dispose();
        var replied = await NextAsync(id);
        Assert.Equal((original.Id, _author, _replier), (replied.PostId, replied.PostAuthorAccountId, replied.ReplierAccountId));

        // Taken off and published again: announced the first time only.
        (await SendAsync(HttpMethod.Post, $"/api/v1/posts/{id}/unpublish", null, _replier)).Dispose();
        (await SendAsync(HttpMethod.Post, $"/api/v1/posts/{id}/publish", null, _replier)).Dispose();

        // A reply to one's own post announces nothing.
        var own = (await CreateReplyAsync(original.Id, _author)).GetProperty("id").GetGuid();
        (await SendAsync(HttpMethod.Post, $"/api/v1/posts/{own}/publish", null, _author)).Dispose();
        await Task.Delay(500, Ct);
        Assert.Single(_events, e => e.ReplyId == id);
        Assert.DoesNotContain(_events, e => e.ReplyId == own);
    }

    [Fact]
    public async Task ListHasThePublishedRepliesNewestFirstWithoutTheReadersExclusions()
    {
        var original = await PublishAsync(_author, "Оригинал");
        var reader = Guid.CreateVersion7(api.Time.GetUtcNow().AddSeconds(9));
        var blocked = Guid.CreateVersion7(api.Time.GetUtcNow().AddSeconds(10));
        var first = await PublishReplyAsync(_replier, original.Id, "Первый");
        var second = await PublishReplyAsync(_author, original.Id, "Второй");
        var ofBlocked = await PublishReplyAsync(blocked, original.Id, "От заблокированного");
        var deleted = await PublishReplyAsync(_replier, original.Id, "Удалённый");
        await SaveChangedAsync(deleted.Id, p => p.Delete(api.Time.GetUtcNow()));
        var unpublished = await PublishReplyAsync(_replier, original.Id, "Снятый");
        await SaveChangedAsync(unpublished.Id, p => p.Unpublish(api.Time.GetUtcNow()));
        await PublishReplyAsync(_replier, (await PublishAsync(_author, "Другой")).Id, "К другому");
        api.Exclusions.Set(reader, new FeedExclusions([], [], [blocked]));

        var page = await RepliesAsync(original.Id, reader);
        Assert.Equal([second.Id, first.Id], page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()));
        Assert.Equal(2, page.GetProperty("total").GetInt32());
        var card = page.GetProperty("items")[0];
        Assert.Equal(("shown", "Второй"), (card.GetProperty("state").GetString(), card.GetProperty("title").GetString()));
        Assert.Equal(3, (await RepliesAsync(original.Id, null)).GetProperty("total").GetInt32());

        var one = await RepliesAsync(original.Id, reader, "?limit=1");
        Assert.Equal([second.Id], one.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()));
        var next = await RepliesAsync(
            original.Id, reader, $"?limit=1&cursor={Uri.EscapeDataString(one.GetProperty("nextCursor").GetString()!)}");
        Assert.Equal([first.Id], next.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()));

        using var missing = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{Guid.CreateVersion7()}/replies", null, reader);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task DeletingOrTakingOffTheOriginalLeavesTheReplyWithAPlaceholder()
    {
        var original = await PublishAsync(_author, "Оригинал");
        var reply = await PublishReplyAsync(_replier, original.Id, "Ответ");

        await SaveChangedAsync(original.Id, p => p.Unpublish(api.Time.GetUtcNow()));
        var view = await ReadAsync(reply.Id);
        Assert.Equal("unpublished", view.GetProperty("embeddedPosts").GetProperty(original.Id.ToString())
            .GetProperty("state").GetString());

        await SaveChangedAsync(original.Id, p => p.Delete(api.Time.GetUtcNow()));
        view = await ReadAsync(reply.Id);
        Assert.Equal(original.Id, view.GetProperty("replyToPostId").GetGuid());
        Assert.Empty(view.GetProperty("embeddedPosts").EnumerateObject());
        using var list = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{original.Id}/replies", null, null);
        Assert.Equal(HttpStatusCode.NotFound, list.StatusCode);
    }

    private async Task<Post> PublishAsync(Guid author, string title)
    {
        api.Time.Advance(TimeSpan.FromMinutes(1));
        var blog = author == _author ? _authorBlog.Id : Guid.CreateVersion7();
        var post = Post.CreateDraft(author, blog, title, PostFactory.Body("Текст."), api.Time.GetUtcNow());
        post.Publish(api.Time.GetUtcNow());
        await api.SaveAsync<PostsDbContext>(post);
        return post;
    }

    private async Task<Post> PublishReplyAsync(Guid author, Guid original, string title)
    {
        api.Time.Advance(TimeSpan.FromMinutes(1));
        var post = Post.CreateDraft(author, Guid.CreateVersion7(), title, PostFactory.Body("Текст."), api.Time.GetUtcNow());
        post.ReplyTo(original);
        post.Publish(api.Time.GetUtcNow());
        await api.SaveAsync<PostsDbContext>(post);
        return post;
    }

    private async Task SaveChangedAsync(Guid id, Action<Post> change)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PostsDbContext>();
        change((await db.Posts.FindAsync([id], Ct))!);
        await db.SaveChangesAsync(Ct);
    }

    private async Task<JsonElement> CreateReplyAsync(Guid target, Guid? author = null)
    {
        using var response = await SendAsync(HttpMethod.Post, "/api/v1/posts", Input("Ответ.", target), author ?? _replier);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private async Task<JsonElement> RepliesAsync(Guid id, Guid? reader, string query = "")
    {
        using var response = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{id}/replies{query}", null, reader);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private async Task<JsonElement> ReadAsync(Guid id)
    {
        using var response = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{id}", null, null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private async Task<PostReplied> NextAsync(Guid id)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!_events.Any(e => e.ReplyId == id))
        {
            Assert.True(DateTime.UtcNow < deadline, "PostReplied was not published in 30s");
            await Task.Delay(100, Ct);
        }

        return _events.First(e => e.ReplyId == id);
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

    private static string Input(string text, Guid? replyTo) =>
        JsonSerializer.Serialize(new
        {
            title = (string?)null,
            body = JsonDocument.Parse(PostFactory.Body(text)).RootElement,
            replyToPostId = replyTo,
        });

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
