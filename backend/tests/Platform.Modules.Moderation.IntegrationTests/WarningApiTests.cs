using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Npgsql;
using Platform.Modules.Blogs;
using Platform.Modules.Identity;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Posts;
using Platform.Testing.Api;

namespace Platform.Modules.Moderation.IntegrationTests;
/// <summary>
/// E15-06 (FR-MOD, ADR-0198) on a real database: a platform moderator (posts.warn) puts a warning with an explanation
/// over a post, changes its text and takes it off; the post page and the feed card carry it, every change is a line of
/// the moderators' journal, and the moderators' list shows the warned posts.
/// </summary>
public sealed class WarningApiTests(ModerationApi api) : IClassFixture<ModerationApi>, IAsyncLifetime
{
    private const string _text = "Факты в посте не подтверждены источниками.";

    private HttpClient _client = null!;
    private Guid _author;
    private Guid _reader;
    private Guid _moderator;
    private Guid _admin;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        _author = await SaveConfirmedAccountAsync(1, "warning-author@example.com");
        _reader = await SaveConfirmedAccountAsync(2, "warning-reader@example.com");
        _moderator = await SaveConfirmedAccountAsync(3, "warning-moderator@example.com");
        _admin = await SaveConfirmedAccountAsync(4, "warning-admin@example.com");
        await api.SaveAsync<BlogsDbContext>(Subsite.CreatePersonal(_author, api.Time.GetUtcNow()));
        await api.SaveAsync<BlogsDbContext>(Subsite.CreatePersonal(_reader, api.Time.GetUtcNow()));
        await GrantAsync(_moderator, Roles.Moderator);
        await GrantAsync(_admin, Roles.Admin);
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task AModeratorWarnsAPostTheCardAndThePageShowItAndTheJournalKeepsEveryChange()
    {
        var id = await PublishedAsync();
        Assert.Equal(JsonValueKind.Null, (await ReadAsync(id)).GetProperty("moderationWarning").ValueKind);

        using (var warn = await WarnAsync(id, $"  {_text}  ", _moderator))
        {
            Assert.Equal(HttpStatusCode.NoContent, warn.StatusCode);
        }

        // The page, read by anyone, and the card in the feed carry the explanation, trimmed.
        Assert.Equal(_text, (await ReadAsync(id, null)).GetProperty("moderationWarning").GetString());
        Assert.Equal(_text, (await FreshAsync()).Single(i => PostId(i) == id).GetProperty("post")
            .GetProperty("moderationWarning").GetString());

        // The same text again changes nothing and is not journaled twice; another text replaces it.
        (await WarnAsync(id, _text, _moderator)).Dispose();
        using (var change = await WarnAsync(id, "Заголовок вводит в заблуждение.", _admin))
        {
            Assert.Equal(HttpStatusCode.NoContent, change.StatusCode);
        }

        Assert.Equal("Заголовок вводит в заблуждение.", (await ReadAsync(id)).GetProperty("moderationWarning").GetString());

        using (var lift = await SendAsync(HttpMethod.Delete, WarningPath(id), _moderator))
        {
            Assert.Equal(HttpStatusCode.NoContent, lift.StatusCode);
        }

        Assert.Equal(JsonValueKind.Null, (await ReadAsync(id)).GetProperty("moderationWarning").ValueKind);
        Assert.Equal(JsonValueKind.Null, (await FreshAsync()).Single(i => PostId(i) == id).GetProperty("post")
            .GetProperty("moderationWarning").ValueKind);

        // Taking off a warning that is not there changes nothing.
        (await SendAsync(HttpMethod.Delete, WarningPath(id), _moderator)).Dispose();
        var journal = await JournalAsync(id);
        Assert.Equal(
            [("lifted", _moderator, (string?)null), ("applied", _admin, "Заголовок вводит в заблуждение."),
                ("applied", _moderator, _text)],
            journal.Select(e => (
                e.GetProperty("action").GetString(),
                e.GetProperty("actorAccountId").GetGuid(),
                e.GetProperty("note").GetString())));
        Assert.All(journal, e =>
        {
            Assert.Equal("warning", e.GetProperty("kind").GetString());
            Assert.Equal(_author, e.GetProperty("authorAccountId").GetGuid());
        });
    }

    [Fact]
    public async Task OnlyAPlatformModeratorWarns()
    {
        var id = await PublishedAsync();
        using (var guest = await WarnAsync(id, _text, null))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, guest.StatusCode);
        }

        foreach (var account in new[] { _author, _reader })
        {
            using var refused = await WarnAsync(id, _text, account);
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            using var refusedLift = await SendAsync(HttpMethod.Delete, WarningPath(id), account);
            Assert.Equal(HttpStatusCode.Forbidden, refusedLift.StatusCode);
        }

        using (var list = await SendAsync(HttpMethod.Get, "/api/v1/moderation/warnings", _reader))
        {
            Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);
        }

        Assert.Equal(JsonValueKind.Null, (await ReadAsync(id)).GetProperty("moderationWarning").ValueKind);
        Assert.Empty(await JournalAsync(id));
    }

    [Fact]
    public async Task AWarningNeedsAnExplanationOfAtMost500CharactersAndAPostToHangOn()
    {
        var id = await PublishedAsync();
        foreach (var body in new[] { """{"text": "   "}""", "{}", $$"""{"text": "{{new string('а', 501)}}"}""" })
        {
            using var invalid = await SendAsync(HttpMethod.Put, WarningPath(id), _moderator, body);
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            Assert.True((await invalid.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("errors")
                .TryGetProperty("text", out _));
        }

        using (var longest = await WarnAsync(id, new string('а', 500), _moderator))
        {
            Assert.Equal(HttpStatusCode.NoContent, longest.StatusCode);
        }

        using (var missing = await WarnAsync(Guid.NewGuid(), _text, _moderator))
        {
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
            Assert.Equal("moderation.post_not_found", await CodeOf(missing));
        }

        // A repost is not warned: its original is.
        using (var reposted = await SendAsync(HttpMethod.Post, $"/api/v1/posts/{id}/reposts", _reader, "{}"))
        {
            Assert.Equal(HttpStatusCode.Created, reposted.StatusCode);
            var repost = (await reposted.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
            using var refused = await WarnAsync(repost, _text, _moderator);
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            Assert.Equal("moderation.not_applicable", await CodeOf(refused));
        }

        using (var deleted = await SendAsync(HttpMethod.Delete, $"/api/v1/posts/{id}", _author))
        {
            Assert.True(deleted.IsSuccessStatusCode);
        }

        using var gone = await WarnAsync(id, _text, _moderator);
        Assert.Equal(HttpStatusCode.Conflict, gone.StatusCode);
        Assert.Equal("moderation.post_deleted", await CodeOf(gone));
    }

    [Fact]
    public async Task TheWarningOutlivesTakingThePostOffAndTheListShowsTheNewestFirst()
    {
        var older = await PublishedAsync();
        var newer = await DraftAsync();
        (await WarnAsync(older, "Первое.", _moderator)).Dispose();
        api.Time.Advance(TimeSpan.FromMinutes(1));
        // A draft is warned too: the warning waits for its publication.
        (await WarnAsync(newer, "Второе.", _moderator)).Dispose();
        (await SendAsync(HttpMethod.Post, $"/api/v1/posts/{older}/unpublish", _author)).Dispose();
        (await SendAsync(HttpMethod.Post, $"/api/v1/posts/{older}/publish", _author)).Dispose();
        Assert.Equal("Первое.", (await ReadAsync(older)).GetProperty("moderationWarning").GetString());

        using var response = await SendAsync(HttpMethod.Get, "/api/v1/moderation/warnings", _moderator);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var list = (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).EnumerateArray().ToList();
        Assert.Equal([newer, older], list.Select(p => p.GetProperty("id").GetGuid()));
        Assert.Equal("Второе.", list[0].GetProperty("warning").GetString());
        Assert.False(list[0].GetProperty("published").GetBoolean());
        Assert.True(list[1].GetProperty("published").GetBoolean());
        Assert.Equal("Пост", list[1].GetProperty("title").GetString());
    }

    private static string WarningPath(Guid post) => $"/api/v1/moderation/posts/{post}/warning";

    private Task<HttpResponseMessage> WarnAsync(Guid post, string text, Guid? account) =>
        SendAsync(HttpMethod.Put, WarningPath(post), account, JsonSerializer.Serialize(new { text }));

    private static Guid PostId(JsonElement item) => item.GetProperty("post").GetProperty("id").GetGuid();

    private async Task<List<JsonElement>> FreshAsync() =>
        [.. (await _client.GetFromJsonAsync<JsonElement>("/api/v1/feeds/fresh?limit=20", Ct))
            .GetProperty("items").EnumerateArray()];

    private async Task<List<JsonElement>> JournalAsync(Guid post)
    {
        using var response = await SendAsync(HttpMethod.Get, $"/api/v1/moderation/journal?postId={post}", _admin);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return [.. (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).EnumerateArray()];
    }

    private Task<JsonElement> ReadAsync(Guid id) => ReadAsync(id, _author);

    private async Task<JsonElement> ReadAsync(Guid id, Guid? account)
    {
        using var response = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{id}", account);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private async Task GrantAsync(Guid account, string role)
    {
        await using var connection = new NpgsqlConnection(api.DatabaseConnectionString);
        await connection.OpenAsync(Ct);
        await using var insert = new NpgsqlCommand(
            "INSERT INTO identity.account_roles (account_id, role, granted_at) VALUES (@a, @r, now())", connection);
        insert.Parameters.AddWithValue("a", account);
        insert.Parameters.AddWithValue("r", role);
        await insert.ExecuteNonQueryAsync(Ct);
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

    private async Task<Guid> DraftAsync()
    {
        var input = $$"""{"blogId": null, "title": "Пост", "body": {{PostFactory.Body("Текст.")}}}""";
        using var created = await SendAsync(HttpMethod.Post, "/api/v1/posts", _author, input);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
    }

    private async Task<Guid> PublishedAsync()
    {
        var id = await DraftAsync();
        using var published = await SendAsync(HttpMethod.Post, $"/api/v1/posts/{id}/publish", _author);
        Assert.Equal(HttpStatusCode.OK, published.StatusCode);
        return id;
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
