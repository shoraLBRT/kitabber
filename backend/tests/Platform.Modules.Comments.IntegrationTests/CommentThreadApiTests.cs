using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Comments.Contracts;
using Platform.Modules.Identity;
using Platform.Modules.Posts;
using Platform.Testing.Api;

namespace Platform.Modules.Comments.IntegrationTests;

/// <summary>
/// E09-13: the post's author deletes a comment with every reply under it through
/// <c>DELETE /api/v1/comments/{id}/thread</c> (ADR-0184) — only the post's author, only a comment that is there; the
/// rest of the tree stays, and <see cref="CommentThreadDeleted"/> names the authors of the deleted comments.
/// </summary>
public sealed class CommentThreadApiTests(CommentsApi api) : IClassFixture<CommentsApi>, IAsyncLifetime
{
    private HttpClient _client = null!;
    private Guid _author;
    private Guid _reader;
    private Guid _other;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        _author = await SaveConfirmedAccountAsync(1, "author@example.com");
        _reader = await SaveConfirmedAccountAsync(2, "reader@example.com");
        _other = await SaveConfirmedAccountAsync(3, "other@example.com");
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task PostAuthorDeletesTheThreadAndItsAuthorsAreNamed()
    {
        var events = new ConcurrentQueue<CommentThreadDeleted>();
        var endpoint = api.Services.GetRequiredService<IReceiveEndpointConnector>().ConnectReceiveEndpoint(
            $"comments-tests-thread-deleted-{Guid.NewGuid():N}",
            (_, e) => e.Handler<CommentThreadDeleted>(c =>
            {
                events.Enqueue(c.Message);
                return Task.CompletedTask;
            }));
        await endpoint.Ready;
        try
        {
            var post = await SavePostAsync();
            var root = await CreateAsync(post, "Корень", null, _reader);
            var reply = await CreateAsync(post, "Ответ", root, _other);
            var own = await CreateAsync(post, "Ответ автора поста", reply, _author);
            var again = await CreateAsync(post, "Ещё ответ", root, _reader);
            var kept = await CreateAsync(post, "Другая ветка", null, _other);

            using var deleted = await SendAsync(HttpMethod.Delete, $"/api/v1/comments/{root}/thread", _author);

            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
            Assert.Equal([kept], await IdsAsync(post));
            Assert.Equal(1, await StoredCountAsync(post));
            var thread = await WaitForAsync(events, e => e.CommentId == root);
            Assert.Equal((post, _author, 4), (thread.PostId, thread.PostAuthorAccountId, thread.Count));
            Assert.Equal(new[] { _other, _reader }.Order(), thread.AuthorAccountIds.Order());
            Assert.DoesNotContain(own, await IdsAsync(post));
            Assert.DoesNotContain(again, await IdsAsync(post));
        }
        finally
        {
            await endpoint.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task ABranchGoesAndAStubLeftEmptyAboveItToo()
    {
        var post = await SavePostAsync();
        var root = await CreateAsync(post, "Корень", null, _reader);
        var reply = await CreateAsync(post, "Ответ", root, _other);
        var deeper = await CreateAsync(post, "Глубже", reply, _reader);
        (await SendAsync(HttpMethod.Delete, $"/api/v1/comments/{root}", _reader)).Dispose();
        Assert.Equal([root, reply, deeper], await IdsAsync(post));

        using var deleted = await SendAsync(HttpMethod.Delete, $"/api/v1/comments/{reply}/thread", _author);

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Empty(await IdsAsync(post));
        Assert.Equal(0, await StoredCountAsync(post));
    }

    [Fact]
    public async Task PostAuthorDeletesAGuestCommentAndOnlyItsMarkIsKeptForTheBridge()
    {
        // E19-17 (#232): the post's author hides a guest comment from Telegram with its replies.
        var post = await SavePostAsync();
        var now = api.Time.GetUtcNow();
        var guest = Comment.CreateGuest(
            post, parent: null, new GuestAuthor("Иван из Telegram", null), new CommentSource("-100123", "42", null, now),
            "Реклама в комментариях", now);
        var reply = Comment.CreateGuest(
            post, guest, new GuestAuthor("Пётр из Telegram", null), new CommentSource("-100123", "43", null, now),
            "Ответ гостя", now);
        await api.SaveAsync<CommentsDbContext>(guest);
        await api.SaveAsync<CommentsDbContext>(reply);
        Assert.Equal([guest.Id, reply.Id], await IdsAsync(post));

        using var deleted = await SendAsync(HttpMethod.Delete, $"/api/v1/comments/{guest.Id}/thread", _author);

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Empty(await IdsAsync(post));
        // The rows stay as deleted marks with no text: the bridge does not carry them again (FR-TG-6).
        await using var scope = api.Services.CreateAsyncScope();
        var marks = await scope.ServiceProvider.GetRequiredService<CommentsDbContext>().Comments.AsNoTracking()
            .Where(c => c.PostId == post).ToListAsync(Ct);
        Assert.Equal(2, marks.Count);
        Assert.All(marks, c => Assert.Equal((true, string.Empty), (c.IsDeleted, c.Text)));
    }

    [Fact]
    public async Task OnlyThePostAuthorDeletesAThread()
    {
        var post = await SavePostAsync();
        var root = await CreateAsync(post, "Корень", null, _reader);

        using var byReader = await SendAsync(HttpMethod.Delete, $"/api/v1/comments/{root}/thread", _reader);
        Assert.Equal(HttpStatusCode.Forbidden, byReader.StatusCode);
        Assert.Equal(CommentPinEndpoints.NotPostAuthorCode, await CodeOf(byReader));
        using var anonymous = await SendAsync(HttpMethod.Delete, $"/api/v1/comments/{root}/thread", account: null);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        using var unknown = await SendAsync(HttpMethod.Delete, $"/api/v1/comments/{Guid.NewGuid()}/thread", _author);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(CommentEndpoints.CommentNotFoundCode, await CodeOf(unknown));

        Assert.Equal([root], await IdsAsync(post));
    }

    private async Task<Guid[]> IdsAsync(Guid post)
    {
        using var response = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{post}/comments?sort=date", _reader);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var tree = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        return [.. tree.GetProperty("comments").EnumerateArray().Select(c => c.GetProperty("id").GetGuid())];
    }

    private async Task<int> StoredCountAsync(Guid post)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<CommentsDbContext>().Comments
            .CountAsync(c => c.PostId == post, Ct);
    }

    private async Task<Guid> CreateAsync(Guid post, string text, Guid? parentId, Guid account)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/posts/{post}/comments")
        {
            Content = new StringContent(JsonSerializer.Serialize(new { text, parentId }), Encoding.UTF8, "application/json"),
        };
        request.As(account.ToString("D"));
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

    private static async Task<T> WaitForAsync<T>(ConcurrentQueue<T> events, Func<T, bool> match)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!events.Any(match))
        {
            Assert.True(DateTime.UtcNow < deadline, "the event was not published in 30s");
            await Task.Delay(100, Ct);
        }

        return events.First(match);
    }

    private static async Task<string?> CodeOf(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("code").GetString();
}
