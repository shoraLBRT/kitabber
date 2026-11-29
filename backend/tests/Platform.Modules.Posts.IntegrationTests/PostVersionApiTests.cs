using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Blogs;
using Platform.Modules.Identity;
using Platform.Testing.Api;

namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>
/// E07-09 (FR-POST, ADR-0156): <c>/api/v1/posts/{id}/versions</c> — publishing and every saved edit of a published post
/// make a version, a draft's autosaves do not; only the author reads the history; bringing a version back is a new
/// version with every check of an edit; a post keeps the last 50; readers see when the post was edited.
/// </summary>
public sealed class PostVersionApiTests(PostsApi api) : IClassFixture<PostsApi>, IAsyncLifetime
{
    private HttpClient _client = null!;
    private Guid _author;
    private Guid _stranger;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        _author = await SaveConfirmedAccountAsync(1, "versions-author@example.com");
        _stranger = await SaveConfirmedAccountAsync(2, "versions-stranger@example.com");
        var now = api.Time.GetUtcNow();
        await api.SaveAsync<BlogsDbContext>(Subsite.CreatePersonal(_author, now), Subsite.CreatePersonal(_stranger, now));
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task PublishingAndEditsOfThePublishedPostAreVersionsButAutosavesOfTheDraftAreNot()
    {
        var id = await CreateAsync("Про котов", "Первый текст.");
        await EditAsync(id, "Про котов", "Второй текст черновика.");
        await PublishAsync(id);
        Assert.Null((await ReadAsync(id, null)).GetProperty("editedAt").GetString());
        api.Time.Advance(TimeSpan.FromMinutes(10));

        await EditAsync(id, "Про котов и кошек", "Новый текст после публикации.");

        var versions = await VersionsAsync(id);
        Assert.Equal([2, 1], versions.Select(v => v.GetProperty("number").GetInt32()));
        Assert.Equal(["edited", "published"], versions.Select(v => v.GetProperty("kind").GetString()));
        Assert.True(versions[0].GetProperty("current").GetBoolean());
        Assert.False(versions[1].GetProperty("current").GetBoolean());
        Assert.Equal(4, versions[0].GetProperty("words").GetInt32());

        var first = await VersionAsync(id, 1);
        Assert.Equal("Про котов", first.GetProperty("title").GetString());
        var block = Assert.Single(first.GetProperty("blocks").EnumerateArray());
        Assert.Equal("Второй текст черновика.", block.GetProperty("text").GetString());
        Assert.Equal("paragraph", block.GetProperty("type").GetString());

        // A reader sees when the post was edited after it was published.
        var read = await ReadAsync(id, null);
        Assert.Equal(api.Time.GetUtcNow(), read.GetProperty("editedAt").GetDateTimeOffset());
    }

    [Fact]
    public async Task OnlyTheAuthorReadsTheHistory()
    {
        var id = await PublishedAsync("Про котов", "Текст.");

        using (var guest = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{id}/versions", null))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, guest.StatusCode);
        }

        foreach (var path in new[] { "versions", "versions/1" })
        {
            using var stranger = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{id}/{path}", _stranger);
            Assert.Equal(HttpStatusCode.Forbidden, stranger.StatusCode);
        }

        using var restore = await SendAsync(HttpMethod.Post, $"/api/v1/posts/{id}/versions/1/restore", _stranger, "{}");
        Assert.Equal(HttpStatusCode.Forbidden, restore.StatusCode);

        using var missing = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{id}/versions/9", _author);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(PostVersionEndpoints.VersionNotFoundCode, await CodeOf(missing));
    }

    [Fact]
    public async Task BringingAVersionBackIsANewVersionAndRewritesNothing()
    {
        var id = await PublishedAsync("Про котов", "Первый текст.");
        api.Time.Advance(TimeSpan.FromMinutes(5));
        await EditAsync(id, "Про собак", "Второй текст.");
        var revision = (await ReadAsync(id, _author)).GetProperty("revision").GetInt32();

        using (var stale = await SendAsync(
            HttpMethod.Post, $"/api/v1/posts/{id}/versions/1/restore", _author, $$"""{"expectedRevision": {{revision - 1}}}"""))
        {
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
            Assert.Equal(PostEndpoints.RevisionConflictCode, await CodeOf(stale));
        }

        using var response = await SendAsync(
            HttpMethod.Post, $"/api/v1/posts/{id}/versions/1/restore", _author, $$"""{"expectedRevision": {{revision}}}""");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var post = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("Про котов", post.GetProperty("title").GetString());
        Assert.Equal(revision + 1, post.GetProperty("revision").GetInt32());
        var versions = await VersionsAsync(id);
        Assert.Equal([3, 2, 1], versions.Select(v => v.GetProperty("number").GetInt32()));
        Assert.Equal("restored", versions[0].GetProperty("kind").GetString());
        Assert.Equal(1, versions[0].GetProperty("restoredFrom").GetInt32());
        Assert.Equal("Про собак", (await VersionAsync(id, 2)).GetProperty("title").GetString());
        Assert.Equal(
            "Первый текст.",
            (await VersionAsync(id, 3)).GetProperty("blocks")[0].GetProperty("text").GetString());
    }

    [Fact]
    public async Task APostTakenOffDoesNotBringAVersionBackAndPublishingAgainIsAVersion()
    {
        var id = await PublishedAsync("Про котов", "Текст.");
        (await SendAsync(HttpMethod.Post, $"/api/v1/posts/{id}/unpublish", _author)).Dispose();

        using (var refused = await SendAsync(HttpMethod.Post, $"/api/v1/posts/{id}/versions/1/restore", _author, "{}"))
        {
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            Assert.Equal(PostEndpoints.NotPublishedCode, await CodeOf(refused));
        }

        // Autosaves of the post while it is off make no versions; publishing it again does.
        await EditAsync(id, "Про котов", "Текст, поправленный в черновике.");
        await PublishAsync(id);

        var versions = await VersionsAsync(id);
        Assert.Equal(["republished", "published"], versions.Select(v => v.GetProperty("kind").GetString()));
        Assert.NotEqual(JsonValueKind.Null, (await ReadAsync(id, null)).GetProperty("editedAt").ValueKind);
    }

    [Fact]
    public async Task ARollbackPassesTheChecksOfAnEdit()
    {
        var id = await PublishedAsync("Про котов", "Текст.");
        await EditAsync(id, "Про котов", "Другой текст.");
        // The first version is made unpublishable behind the API's back: a rollback is held to the same checks.
        using (var scope = api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PostsDbContext>();
            await db.PostVersions.Where(v => v.PostId == id && v.Number == 1)
                .ExecuteUpdateAsync(s => s.SetProperty(v => v.Title, (string?)null).SetProperty(v => v.Body, Post.EmptyBody), Ct);
        }

        using var response = await SendAsync(HttpMethod.Post, $"/api/v1/posts/{id}/versions/1/restore", _author, "{}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(2, (await VersionsAsync(id)).Count);
    }

    [Fact]
    public async Task APostPublishedBeforeVersionsGetsItsFirstVersionOnItsFirstEdit()
    {
        var id = await PublishedAsync("Про котов", "Как опубликовано.");
        using (var scope = api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PostsDbContext>();
            await db.PostVersions.Where(v => v.PostId == id).ExecuteDeleteAsync(Ct);
        }

        await EditAsync(id, "Про котов", "Поправлено.");

        var versions = await VersionsAsync(id);
        Assert.Equal(["edited", "published"], versions.Select(v => v.GetProperty("kind").GetString()));
        Assert.Equal(
            "Как опубликовано.",
            (await VersionAsync(id, 1)).GetProperty("blocks")[0].GetProperty("text").GetString());
    }

    [Fact]
    public async Task APostKeepsTheLastFiftyVersions()
    {
        var id = await PublishedAsync("Про котов", "Правка 0.");
        for (var i = 1; i <= PostVersions.Cap; i++)
        {
            await EditAsync(id, "Про котов", $"Правка {i}.");
        }

        var versions = await VersionsAsync(id);
        Assert.Equal(PostVersions.Cap, versions.Count);
        Assert.Equal(PostVersions.Cap + 1, versions[0].GetProperty("number").GetInt32());
        Assert.Equal(2, versions[^1].GetProperty("number").GetInt32());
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

    private static string Input(string title, string text) =>
        $$"""{"title": {{JsonSerializer.Serialize(title)}}, "body": {{PostFactory.Body(text)}}}""";

    private async Task<Guid> CreateAsync(string title, string text)
    {
        using var response = await SendAsync(HttpMethod.Post, "/api/v1/posts", _author, Input(title, text));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
    }

    private async Task EditAsync(Guid id, string title, string text)
    {
        using var response = await SendAsync(HttpMethod.Put, $"/api/v1/posts/{id}", _author, Input(title, text));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private async Task PublishAsync(Guid id)
    {
        using var response = await SendAsync(HttpMethod.Post, $"/api/v1/posts/{id}/publish", _author);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private async Task<Guid> PublishedAsync(string title, string text)
    {
        var id = await CreateAsync(title, text);
        await PublishAsync(id);
        return id;
    }

    private async Task<JsonElement> ReadAsync(Guid id, Guid? account)
    {
        using var response = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{id}", account);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private async Task<List<JsonElement>> VersionsAsync(Guid id)
    {
        using var response = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{id}/versions", _author);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return [.. (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("items").EnumerateArray()];
    }

    private async Task<JsonElement> VersionAsync(Guid id, int number)
    {
        using var response = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{id}/versions/{number}", _author);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, Guid? account, string? content = null)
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
