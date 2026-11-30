using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Identity;
using Platform.Modules.Posts;
using Platform.Testing.Api;

namespace Platform.Modules.Comments.IntegrationTests;

/// <summary>
/// E09-12: the post's author pins a comment through <c>/api/v1/comments/{id}/pin</c> (ADR-0167) — only the post's
/// author, only a comment under the post, one per post; the tree puts it first, marked, in either order.
/// </summary>
public sealed class CommentPinApiTests(CommentsApi api) : IClassFixture<CommentsApi>, IAsyncLifetime
{
    private HttpClient _client = null!;
    private Guid _author;
    private Guid _reader;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        _author = await SaveConfirmedAccountAsync(1, "author@example.com");
        _reader = await SaveConfirmedAccountAsync(2, "reader@example.com");
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task PostAuthorPinsACommentThatComesFirstMarkedInEitherOrder()
    {
        var post = await SavePostAsync();
        var first = await CreateAsync(post, "Первый", parentId: null);
        var second = await CreateAsync(post, "Второй", parentId: null);
        var reply = await CreateAsync(post, "Ответ", first);
        var third = await CreateAsync(post, "Третий", parentId: null);

        using var pinned = await SendAsync(HttpMethod.Put, $"/api/v1/comments/{second}/pin", _author);
        Assert.Equal(HttpStatusCode.NoContent, pinned.StatusCode);

        foreach (var sort in new[] { "popular", "date" })
        {
            var tree = await TreeAsync(post, sort);
            var ids = IdsOf(tree);
            Assert.Equal(second, ids[0]);
            Assert.Single(ids, id => id == second);
            Assert.Equal(4, ids.Length);
            Assert.Equal([second], PinnedOf(tree));
        }

        Assert.Equal([second, first, reply, third], IdsOf(await TreeAsync(post, "popular")));
    }

    [Fact]
    public async Task NewPinReplacesTheOldAndUnpinPutsTheCommentBack()
    {
        var post = await SavePostAsync();
        var first = await CreateAsync(post, "Первый", parentId: null);
        var second = await CreateAsync(post, "Второй", parentId: null);

        (await SendAsync(HttpMethod.Put, $"/api/v1/comments/{first}/pin", _author)).Dispose();
        (await SendAsync(HttpMethod.Put, $"/api/v1/comments/{second}/pin", _author)).Dispose();
        Assert.Equal([second], PinnedOf(await TreeAsync(post, "popular")));
        Assert.Equal(1, await PinnedCountAsync(post));

        using var unpinned = await SendAsync(HttpMethod.Delete, $"/api/v1/comments/{second}/pin", _author);
        Assert.Equal(HttpStatusCode.NoContent, unpinned.StatusCode);
        var tree = await TreeAsync(post, "popular");
        Assert.Empty(PinnedOf(tree));
        Assert.Equal([first, second], IdsOf(tree));
    }

    [Fact]
    public async Task OnlyThePostAuthorPinsAndOnlyACommentUnderThePost()
    {
        var post = await SavePostAsync();
        var root = await CreateAsync(post, "Корень", parentId: null);
        var reply = await CreateAsync(post, "Ответ", root);

        using var byReader = await SendAsync(HttpMethod.Put, $"/api/v1/comments/{root}/pin", _reader);
        Assert.Equal(HttpStatusCode.Forbidden, byReader.StatusCode);
        Assert.Equal(CommentPinEndpoints.NotPostAuthorCode, await CodeOf(byReader));
        using var unpinByReader = await SendAsync(HttpMethod.Delete, $"/api/v1/comments/{root}/pin", _reader);
        Assert.Equal(HttpStatusCode.Forbidden, unpinByReader.StatusCode);
        using var anonymous = await SendAsync(HttpMethod.Put, $"/api/v1/comments/{root}/pin", account: null);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        using var ofReply = await SendAsync(HttpMethod.Put, $"/api/v1/comments/{reply}/pin", _author);
        Assert.Equal(HttpStatusCode.Conflict, ofReply.StatusCode);
        Assert.Equal(CommentPinEndpoints.NotTopLevelCode, await CodeOf(ofReply));
        using var unknown = await SendAsync(HttpMethod.Put, $"/api/v1/comments/{Guid.NewGuid()}/pin", _author);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(0, await PinnedCountAsync(post));
    }

    [Fact]
    public async Task DeletingThePinnedCommentTakesThePinOff()
    {
        var post = await SavePostAsync();
        var root = await CreateAsync(post, "Корень", parentId: null);
        await CreateAsync(post, "Ответ", root);
        (await SendAsync(HttpMethod.Put, $"/api/v1/comments/{root}/pin", _author)).Dispose();

        using var deleted = await SendAsync(HttpMethod.Delete, $"/api/v1/comments/{root}", _reader);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        Assert.Empty(PinnedOf(await TreeAsync(post, "popular")));
        using var again = await SendAsync(HttpMethod.Put, $"/api/v1/comments/{root}/pin", _author);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal(CommentPinEndpoints.DeletedCode, await CodeOf(again));
    }

    [Fact]
    public async Task OwnCommentsTellThePostAuthor()
    {
        var post = await SavePostAsync();

        using var ofAuthor = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{post}/comments/mine", _author);
        using var ofReader = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{post}/comments/mine", _reader);

        Assert.True((await ofAuthor.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("postAuthor").GetBoolean());
        Assert.False((await ofReader.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("postAuthor").GetBoolean());
    }

    private async Task<JsonElement> TreeAsync(Guid post, string sort)
    {
        using var response = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{post}/comments?sort={sort}", _reader);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private async Task<int> PinnedCountAsync(Guid post)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<CommentsDbContext>().Comments
            .CountAsync(c => c.PostId == post && c.PinnedAt != null, Ct);
    }

    private async Task<Guid> CreateAsync(Guid post, string text, Guid? parentId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/posts/{post}/comments")
        {
            Content = new StringContent(JsonSerializer.Serialize(new { text, parentId }), Encoding.UTF8, "application/json"),
        };
        request.As(_reader.ToString("D"));
        using var response = await _client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        api.Time.Advance(TimeSpan.FromSeconds(1));
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
    }

    private async Task<Guid> SavePostAsync()
    {
        var now = api.Time.GetUtcNow();
        var post = Post.CreateDraft(_author, Guid.CreateVersion7(now), "Пост", PostFactory.Body("Текст поста."), now);
        post.Publish(now);
        await api.SaveAsync<PostsDbContext>(post);
        api.Time.Advance(TimeSpan.FromSeconds(1));
        return post.Id;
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

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, Guid? account)
    {
        using var request = new HttpRequestMessage(method, path);
        if (account is { } id)
        {
            request.As(id.ToString("D"));
        }

        return await _client.SendAsync(request, Ct);
    }

    private static Guid[] IdsOf(JsonElement tree) =>
        [.. tree.GetProperty("comments").EnumerateArray().Select(c => c.GetProperty("id").GetGuid())];

    private static Guid[] PinnedOf(JsonElement tree) =>
        [.. tree.GetProperty("comments").EnumerateArray()
            .Where(c => c.GetProperty("pinned").GetBoolean())
            .Select(c => c.GetProperty("id").GetGuid())];

    private static async Task<string?> CodeOf(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("code").GetString();
}
