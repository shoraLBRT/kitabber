using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Platform.Modules.Blogs;
using Platform.Modules.Comments;
using Platform.Modules.Posts;
using Platform.Testing.Api;

namespace Platform.Modules.Reactions.IntegrationTests;

/// <summary>
/// E10-04 (ADR-0129): who reacted, through <c>/api/v1/posts/{postId}/reactors</c> and
/// <c>/api/v1/comments/{id}/reactors</c> — the newest reactions first, page by page with a cursor, each person by their
/// personal blog with their reaction; a hidden profile stays in the list, and a guest gets no list under a post whose
/// author shows posts to signed-in readers only.
/// </summary>
public sealed class ReactorListApiTests(ReactionsApi api) : IClassFixture<ReactionsApi>, IAsyncLifetime
{
    private HttpClient _client = null!;
    private Guid _author;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        _author = await PersonAsync("Автор");
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task ThePostsReactorsComeNewestFirstPageByPage()
    {
        var post = await PostAsync();
        var anna = await PersonAsync("Анна");
        var boris = await PersonAsync("Борис");
        var vera = await PersonAsync("Вера");
        await ReactAsync(ReactionTarget.Post, post, post, anna, ReactionKind.Like);
        await ReactAsync(ReactionTarget.Post, post, post, boris, ReactionKind.Heart);
        await ReactAsync(ReactionTarget.Post, post, post, vera, ReactionKind.Clap);

        var first = await ListAsync($"/api/v1/posts/{post}/reactors?limit=2", account: null);
        Assert.Equal(["Вера:clap", "Борис:heart"], Rows(first));
        var cursor = first.GetProperty("nextCursor").GetString();
        Assert.NotNull(cursor);

        var second = await ListAsync($"/api/v1/posts/{post}/reactors?limit=2&cursor={cursor}", account: null);
        Assert.Equal(["Анна:like"], Rows(second));
        Assert.Equal(JsonValueKind.Null, second.GetProperty("nextCursor").ValueKind);
    }

    [Fact]
    public async Task ACommentsReactorsAreItsOwn()
    {
        var post = await PostAsync();
        var commenter = await PersonAsync("Комментатор");
        var comment = Comment.CreateNative(commenter, post, parent: null, "Комментарий", api.Time.GetUtcNow());
        await api.SaveAsync<CommentsDbContext>(comment);
        var anna = await PersonAsync("Анна");
        var boris = await PersonAsync("Борис");
        await ReactAsync(ReactionTarget.Post, post, post, anna, ReactionKind.Like);
        await ReactAsync(ReactionTarget.Comment, comment.Id, post, boris, ReactionKind.Idea);

        Assert.Equal(["Борис:idea"], Rows(await ListAsync($"/api/v1/comments/{comment.Id}/reactors", account: null)));
        Assert.Equal(["Анна:like"], Rows(await ListAsync($"/api/v1/posts/{post}/reactors", account: null)));
    }

    [Fact]
    public async Task AHiddenProfileStaysInTheListForGuests()
    {
        var post = await PostAsync();
        var hidden = await PersonAsync("Скрытая");
        await PrivacyAsync(hidden, hiddenProfile: true, showPostsToEveryone: false);
        await ReactAsync(ReactionTarget.Post, post, post, hidden, ReactionKind.Like);

        // Its name and avatar are what the card of its own post shows anyway (ADR-0128 «Чего здесь нет»).
        Assert.Equal(["Скрытая:like"], Rows(await ListAsync($"/api/v1/posts/{post}/reactors", account: null)));
    }

    [Fact]
    public async Task AGuestGetsNoListUnderAPostHiddenFromGuests()
    {
        var post = await PostAsync();
        var commenter = await PersonAsync("Комментатор");
        var comment = Comment.CreateNative(commenter, post, parent: null, "Комментарий", api.Time.GetUtcNow());
        await api.SaveAsync<CommentsDbContext>(comment);
        var reader = await PersonAsync("Читатель");
        await ReactAsync(ReactionTarget.Post, post, post, reader, ReactionKind.Like);
        await PrivacyAsync(_author, hiddenProfile: true, showPostsToEveryone: false);

        foreach (var path in new[] { $"/api/v1/posts/{post}/reactors", $"/api/v1/comments/{comment.Id}/reactors" })
        {
            using var guest = await SendAsync(path, account: null);
            Assert.Equal(HttpStatusCode.Forbidden, guest.StatusCode);
            Assert.Equal(ReactorListEndpoints.SignInRequiredCode, await CodeOf(guest));
        }

        Assert.Equal(["Читатель:like"], Rows(await ListAsync($"/api/v1/posts/{post}/reactors", account: reader)));

        // Showing posts to everyone opens the list to guests again.
        await PrivacyAsync(_author, hiddenProfile: true, showPostsToEveryone: true);
        Assert.Equal(["Читатель:like"], Rows(await ListAsync($"/api/v1/posts/{post}/reactors", account: null)));
    }

    [Fact]
    public async Task AnUnknownTargetIsNotFoundAndABadCursorIsRefused()
    {
        using var noPost = await SendAsync($"/api/v1/posts/{Guid.NewGuid()}/reactors", account: null);
        Assert.Equal(HttpStatusCode.NotFound, noPost.StatusCode);
        Assert.Equal(ReactionEndpoints.PostNotFoundCode, await CodeOf(noPost));

        using var noComment = await SendAsync($"/api/v1/comments/{Guid.NewGuid()}/reactors", account: null);
        Assert.Equal(HttpStatusCode.NotFound, noComment.StatusCode);
        Assert.Equal(ReactionEndpoints.CommentNotFoundCode, await CodeOf(noComment));

        var post = await PostAsync();
        using var badCursor = await SendAsync($"/api/v1/posts/{post}/reactors?cursor=not-a-cursor", account: null);
        Assert.Equal(HttpStatusCode.BadRequest, badCursor.StatusCode);
        using var badLimit = await SendAsync($"/api/v1/posts/{post}/reactors?limit=0", account: null);
        Assert.Equal(HttpStatusCode.BadRequest, badLimit.StatusCode);
    }

    // An account with its personal blog under that name.
    private async Task<Guid> PersonAsync(string name)
    {
        var now = api.Time.GetUtcNow();
        var account = Guid.CreateVersion7(now);
        var blog = Subsite.CreatePersonal(account, now);
        blog.Rename(name);
        await api.SaveAsync<BlogsDbContext>(blog);
        api.Time.Advance(TimeSpan.FromSeconds(1));
        return account;
    }

    private async Task<Guid> PostAsync()
    {
        var now = api.Time.GetUtcNow();
        var post = Post.CreateDraft(_author, Guid.CreateVersion7(now), "Пост", PostFactory.Body("Текст поста."), now);
        post.Publish(now);
        await api.SaveAsync<PostsDbContext>(post);
        api.Time.Advance(TimeSpan.FromSeconds(1));
        return post.Id;
    }

    private async Task ReactAsync(ReactionTarget target, Guid targetId, Guid postId, Guid account, ReactionKind kind)
    {
        await api.SaveAsync<ReactionsDbContext>(
            Reaction.Put(target, targetId, postId, account, kind, api.Time.GetUtcNow()));
        api.Time.Advance(TimeSpan.FromSeconds(1));
    }

    private async Task PrivacyAsync(Guid owner, bool hiddenProfile, bool showPostsToEveryone)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, "/api/v1/profiles/me/privacy")
        {
            Content = JsonContent.Create(new { hiddenProfile, showPostsToEveryone }),
        };
        request.As(owner.ToString("D"));
        using var response = await _client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private async Task<HttpResponseMessage> SendAsync(string path, Guid? account)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (account is { } id)
        {
            request.As(id.ToString("D"));
        }

        return await _client.SendAsync(request, Ct);
    }

    private async Task<JsonElement> ListAsync(string path, Guid? account)
    {
        using var response = await SendAsync(path, account);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private static string[] Rows(JsonElement page) =>
        [.. page.GetProperty("items").EnumerateArray()
            .Select(r => $"{r.GetProperty("name").GetString()}:{r.GetProperty("kind").GetString()}")];

    private static async Task<string?> CodeOf(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("code").GetString();
}
