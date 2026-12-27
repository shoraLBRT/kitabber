using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Blogs;
using Platform.Modules.Identity;
using Platform.Modules.Posts;
using Platform.Modules.Reactions;
using Platform.Testing.Api;

namespace Platform.Modules.Comments.IntegrationTests;

/// <summary>
/// Posts their author keeps from guests (ADR-0128) take the comments under them, their titles and the list of their
/// reposts with them: a guest is asked to sign in or does not see them, a signed-in reader sees everything.
/// </summary>
public sealed class GuestPrivacyCommentApiTests(CommentsApi api) : IClassFixture<CommentsApi>, IAsyncLifetime
{
    private HttpClient _client = null!;
    private Guid _author;
    private Subsite _commenterBlog = null!;
    private Post _post = null!;
    private Comment _comment = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        var now = api.Time.GetUtcNow();
        _author = Guid.CreateVersion7(now);
        var commenter = Guid.CreateVersion7(now);
        var blog = Subsite.CreatePersonal(_author, now);
        _commenterBlog = Subsite.CreatePersonal(commenter, now);
        await api.SaveAsync<BlogsDbContext>(blog, _commenterBlog);
        _post = Post.CreateDraft(_author, blog.Id, "Только для вошедших", PostFactory.Body("Текст."), now);
        _post.Publish(now);
        await api.SaveAsync<PostsDbContext>(_post);
        _comment = Comment.CreateNative(commenter, _post.Id, parent: null, "Комментарий", now);
        await api.SaveAsync<CommentsDbContext>(_comment);
        await api.SaveAsync<ReactionsDbContext>(
            new Rating { TargetKind = ReactionTarget.Comment, TargetId = _comment.Id, PostId = _post.Id, Value = 5 });
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Theory]
    [InlineData("posts/{post}/comments", CommentEndpoints.SignInRequiredCode)]
    [InlineData("comments/{comment}/branch", CommentEndpoints.SignInRequiredCode)]
    [InlineData("comments/{comment}/place", CommentEndpoints.SignInRequiredCode)]
    [InlineData("posts/{post}/reposts", PostEndpoints.SignInRequiredCode)]
    public async Task GuestIsAskedToSignInAndASignedInReaderIsNot(string path, string code)
    {
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(path, reader: null)).Status);

        await HidePostsAsync();
        var guest = await GetAsync(path, reader: null);

        Assert.Equal(HttpStatusCode.Forbidden, guest.Status);
        Assert.Equal(code, guest.Body.GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(path, Guid.CreateVersion7())).Status);
    }

    [Theory]
    [InlineData("comments/popular", "comments")]
    [InlineData("comments/blogs/{blog}", "items")]
    public async Task ListsOfCommentsLeaveThemOutForAGuest(string path, string list)
    {
        Assert.Equal(1, await CountAsync(path, list, reader: null));

        await HidePostsAsync();

        Assert.Equal(0, await CountAsync(path, list, reader: null));
        Assert.Equal(1, await CountAsync(path, list, Guid.CreateVersion7()));
    }

    private async Task HidePostsAsync()
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, "/api/v1/profiles/me/privacy")
        {
            Content = JsonContent.Create(new { hiddenProfile = true, showPostsToEveryone = false }),
        };
        request.As(_author.ToString("D"));
        using var response = await _client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private async Task<int> CountAsync(string path, string list, Guid? reader)
    {
        var (status, body) = await GetAsync(path, reader);
        Assert.Equal(HttpStatusCode.OK, status);
        return body.GetProperty(list).GetArrayLength();
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> GetAsync(string path, Guid? reader)
    {
        var address = path
            .Replace("{post}", _post.Id.ToString("D"), StringComparison.Ordinal)
            .Replace("{comment}", _comment.Id.ToString("D"), StringComparison.Ordinal)
            .Replace("{blog}", _commenterBlog.Id.ToString("D"), StringComparison.Ordinal);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/" + address);
        if (reader is { } id)
        {
            request.As(id.ToString("D"));
        }

        using var response = await _client.SendAsync(request, Ct);
        return (response.StatusCode, await response.Content.ReadFromJsonAsync<JsonElement>(Ct));
    }
}
