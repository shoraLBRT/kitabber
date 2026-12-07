using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Platform.Modules.Notifications.Threads;
using Platform.Modules.Posts;
using Platform.Testing.Api;

namespace Platform.Modules.Notifications.IntegrationTests;

/// <summary>
/// E12-08 (FR-NOTIFY, ADR-0214): «Отписаться от треда» through <c>/api/v1/notifications/me/muted-threads/{postId}</c> — off and
/// on again for the signed-in account alone, the state in the rows of the feed, no thread of a post nobody published,
/// no access for a guest. What a muted thread no longer notifies of is in <see cref="NotificationGenerationTests"/>.
/// </summary>
public sealed class MutedThreadApiTests(NotificationsApi api) : IClassFixture<NotificationsApi>, IAsyncLifetime
{
    private readonly Guid _anna = Guid.CreateVersion7();
    private readonly Guid _boris = Guid.CreateVersion7();
    private Guid _post;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        var now = api.Time.GetUtcNow();
        var post = Post.CreateDraft(_boris, Guid.CreateVersion7(), "Про горы", """{"blocks":[]}""", now);
        post.Publish(now);
        await api.SaveAsync<PostsDbContext>(post);
        _post = post.Id;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task AThreadIsMutedAndBroughtBackForItsAccountAlone()
    {
        Assert.False(await MutedAsync(HttpMethod.Get, _anna));
        Assert.True(await MutedAsync(HttpMethod.Put, _anna));
        Assert.True(await MutedAsync(HttpMethod.Put, _anna));
        Assert.True(await MutedAsync(HttpMethod.Get, _anna));
        Assert.False(await MutedAsync(HttpMethod.Get, _boris));
        Assert.False(await MutedAsync(HttpMethod.Delete, _boris));
        Assert.True(await MutedAsync(HttpMethod.Get, _anna));

        Assert.False(await MutedAsync(HttpMethod.Delete, _anna));
        Assert.False(await MutedAsync(HttpMethod.Delete, _anna));
        Assert.False(await MutedAsync(HttpMethod.Get, _anna));
    }

    [Fact]
    public async Task TheRowsOfTheFeedSayWhetherTheirThreadIsMuted()
    {
        await api.SaveAsync<NotificationsDbContext>(
            Row(NotificationType.CommentReply, _post),
            Row(NotificationType.PostComment, Guid.CreateVersion7()),
            Row(NotificationType.Reaction, _post));
        await MutedAsync(HttpMethod.Put, _anna);

        using var response = await SendAsync(HttpMethod.Get, "/api/v1/notifications/me", _anna);
        var rows = (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("items").EnumerateArray()
            .ToDictionary(i => i.GetProperty("type").GetString()!, i => i.GetProperty("threadMuted"));

        Assert.Equal(JsonValueKind.True, rows["comment_reply"].ValueKind);
        Assert.Equal(JsonValueKind.False, rows["post_comment"].ValueKind);
        Assert.Equal(JsonValueKind.Null, rows["reaction"].ValueKind);
    }

    [Fact]
    public async Task AnUnknownPostHasNoThread()
    {
        using var response = await SendAsync(HttpMethod.Put, Path(Guid.CreateVersion7()), _anna);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(
            MutedThreadEndpoints.PostNotFoundCode,
            (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("code").GetString());
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("PUT")]
    [InlineData("DELETE")]
    public async Task AGuestHasNoThreads(string method)
    {
        using var response = await SendAsync(new HttpMethod(method), Path(_post), null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private static string Path(Guid post) => $"/api/v1/notifications/me/muted-threads/{post}";

    private Notification Row(NotificationType type, Guid post) => new()
    {
        Id = Guid.CreateVersion7(),
        RecipientAccountId = _anna,
        Type = type,
        ActorAccountId = _boris,
        PostId = post,
        SourceKey = Guid.NewGuid().ToString("N"),
        CreatedAt = api.Time.GetUtcNow(),
    };

    private async Task<bool> MutedAsync(HttpMethod method, Guid account)
    {
        using var response = await SendAsync(method, Path(_post), account);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("muted").GetBoolean();
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, Guid? account)
    {
        using var client = api.CreateClient();
        using var request = new HttpRequestMessage(method, path);
        if (account is { } id)
        {
            request.As(id.ToString("D"));
        }

        return await client.SendAsync(request, Ct);
    }
}
