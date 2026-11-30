using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Platform.Modules.Blogs;
using Platform.Modules.Identity;
using Platform.Modules.Posts;
using Platform.Modules.Posts.Contracts;
using Platform.Testing.Api;

namespace Platform.Modules.Comments.IntegrationTests;

/// <summary>
/// E05-24 (ADR-0150): who may comment under a post is checked by the server. Under a post closed to everyone only its
/// author writes; under a post for subscribers only the subscribers of the author's blog and the author do, a reply
/// being a comment all the same; the comments already written stay shown, and the tree tells the reader why the form
/// is closed.
/// </summary>
public sealed class CommentPermissionApiTests(CommentsApi api) : IClassFixture<CommentsApi>, IAsyncLifetime
{
    private HttpClient _client = null!;
    private Guid _author;
    private Guid _subscriber;
    private Guid _reader;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        var tag = Guid.CreateVersion7().ToString("N")[..8];
        _author = await SaveConfirmedAccountAsync(1, $"author{tag}@example.com");
        _subscriber = await SaveConfirmedAccountAsync(2, $"subscriber{tag}@example.com");
        _reader = await SaveConfirmedAccountAsync(3, $"reader{tag}@example.com");
        var blog = Subsite.CreatePersonal(_author, api.Time.GetUtcNow());
        await api.SaveAsync<BlogsDbContext>(blog);
        using var subscribed = await SendAsync(HttpMethod.Put, $"/api/v1/blogs/{blog.Id}/subscription", null, _subscriber);
        Assert.True(subscribed.IsSuccessStatusCode, subscribed.StatusCode.ToString());
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task UnderAPostClosedToEveryoneOnlyItsAuthorWrites()
    {
        var post = await SavePostAsync(PostCommentPolicy.Everyone);
        var earlier = await CreateAsync(post.Id, "Написан до закрытия", null, _reader);
        await ChangePolicyAsync(post.Id, PostCommentPolicy.Nobody);

        using var reader = await CommentAsync(post.Id, "Комментарий", null, _reader);
        using var reply = await CommentAsync(post.Id, "Ответ", earlier, _subscriber);
        using var author = await CommentAsync(post.Id, "От автора", earlier, _author);

        Assert.Equal(HttpStatusCode.Forbidden, reader.StatusCode);
        Assert.Equal(CommentEndpoints.ClosedCode, await CodeOf(reader));
        Assert.Equal(HttpStatusCode.Forbidden, reply.StatusCode);
        Assert.Equal(CommentEndpoints.ClosedCode, await CodeOf(reply));
        Assert.Equal(HttpStatusCode.Created, author.StatusCode);

        // What was written before stays shown, and the tree says why the form is closed.
        var tree = await TreeAsync(post.Id, _reader);
        Assert.Equal(2, tree.GetProperty("comments").GetArrayLength());
        Assert.Equal("nobody", tree.GetProperty("closed").GetString());
        Assert.Equal(JsonValueKind.Null, (await TreeAsync(post.Id, _author)).GetProperty("closed").ValueKind);
        var branch = await _client.GetFromJsonAsync<JsonElement>($"/api/v1/comments/{earlier}/branch", Ct);
        Assert.Equal("nobody", branch.GetProperty("closed").GetString());
    }

    [Fact]
    public async Task UnderAPostForSubscribersOnlyTheSubscribersAndTheAuthorWrite()
    {
        var post = await SavePostAsync(PostCommentPolicy.Subscribers);

        using var reader = await CommentAsync(post.Id, "Комментарий", null, _reader);
        using var subscriber = await CommentAsync(post.Id, "От подписчика", null, _subscriber);
        using var author = await CommentAsync(post.Id, "От автора", null, _author);

        Assert.Equal(HttpStatusCode.Forbidden, reader.StatusCode);
        Assert.Equal(CommentEndpoints.ClosedCode, await CodeOf(reader));
        Assert.Equal(HttpStatusCode.Created, subscriber.StatusCode);
        Assert.Equal(HttpStatusCode.Created, author.StatusCode);
        Assert.Equal("subscribers", (await TreeAsync(post.Id, _reader)).GetProperty("closed").GetString());
        Assert.Equal("subscribers", (await TreeAsync(post.Id, account: null)).GetProperty("closed").GetString());
        Assert.Equal(JsonValueKind.Null, (await TreeAsync(post.Id, _subscriber)).GetProperty("closed").ValueKind);

        // The site reads the tree without the person's token: their own answer comes with their own comments.
        Assert.Equal("subscribers", (await MineAsync(post.Id, _reader)).GetProperty("closed").GetString());
        Assert.Equal(JsonValueKind.Null, (await MineAsync(post.Id, _subscriber)).GetProperty("closed").ValueKind);
        Assert.Equal(JsonValueKind.Null, (await MineAsync(post.Id, _author)).GetProperty("closed").ValueKind);
    }

    [Fact]
    public async Task AReaderTheAuthorBlockedIsToldSoBeforeWriting()
    {
        var post = await SavePostAsync(PostCommentPolicy.Everyone);
        using var blocked = await SendAsync(HttpMethod.Put, $"/api/v1/preferences/me/blocks/{_reader}", null, _author);
        Assert.True(blocked.IsSuccessStatusCode, blocked.StatusCode.ToString());

        using var refused = await CommentAsync(post.Id, "Комментарий", null, _reader);

        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal(CommentEndpoints.BlockedCode, await CodeOf(refused));
        Assert.Equal("blocked", (await MineAsync(post.Id, _reader)).GetProperty("closed").GetString());
        // The tree everyone reads does not tell who is blocked.
        Assert.Equal(JsonValueKind.Null, (await TreeAsync(post.Id, _reader)).GetProperty("closed").ValueKind);
        Assert.Equal(JsonValueKind.Null, (await MineAsync(post.Id, _subscriber)).GetProperty("closed").ValueKind);
    }

    private async Task<JsonElement> MineAsync(Guid postId, Guid account)
    {
        using var response = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{postId}/comments/mine", null, account);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    [Fact]
    public async Task UnderAnOpenPostEveryoneWrites()
    {
        var post = await SavePostAsync(PostCommentPolicy.Everyone);

        using var reader = await CommentAsync(post.Id, "Комментарий", null, _reader);

        Assert.Equal(HttpStatusCode.Created, reader.StatusCode);
        Assert.Equal(JsonValueKind.Null, (await TreeAsync(post.Id, _reader)).GetProperty("closed").ValueKind);
    }

    private async Task<JsonElement> TreeAsync(Guid postId, Guid? account)
    {
        using var response = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{postId}/comments", null, account);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private async Task<Guid> CreateAsync(Guid postId, string text, Guid? parentId, Guid account)
    {
        using var response = await CommentAsync(postId, text, parentId, account);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        api.Time.Advance(TimeSpan.FromSeconds(1));
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
    }

    private Task<HttpResponseMessage> CommentAsync(Guid postId, string text, Guid? parentId, Guid account) =>
        SendAsync(
            HttpMethod.Post,
            $"/api/v1/posts/{postId}/comments",
            JsonSerializer.Serialize(new { text, parentId }),
            account);

    private async Task<Post> SavePostAsync(PostCommentPolicy policy)
    {
        var now = api.Time.GetUtcNow();
        var post = Post.CreateDraft(_author, Guid.CreateVersion7(now), "Пост", PostFactory.Body("Текст поста."), now);
        post.Configure(coverMediaId: null, policy);
        post.Publish(now);
        await api.SaveAsync<PostsDbContext>(post);
        api.Time.Advance(TimeSpan.FromSeconds(1));
        return post;
    }

    // The author changes the choice through the post's own endpoint, as the editor does.
    private async Task ChangePolicyAsync(Guid postId, PostCommentPolicy policy)
    {
        using var read = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{postId}", null, _author);
        var view = await read.Content.ReadFromJsonAsync<JsonElement>(Ct);
        var input = new
        {
            title = view.GetProperty("title").GetString(),
            body = view.GetProperty("body"),
            comments = PostRules.CommentPolicyNames[policy],
        };
        using var changed = await SendAsync(HttpMethod.Put, $"/api/v1/posts/{postId}", JsonSerializer.Serialize(input), _author);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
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

    private static async Task<string?> CodeOf(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("code").GetString();
}
