using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Npgsql;
using Platform.Modules.Identity;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Moderation.Contracts;
using Platform.Modules.Posts;
using Platform.Testing.Api;
using Platform.Testing.Containers;

namespace Platform.Modules.Moderation.IntegrationTests;

/// <summary>The API host with premoderation of the two first posts of a new account on (the test default turns it off).</summary>
public sealed class PremoderationApi : IntegrationApiFactory
{
    public PremoderationApi(PostgresFixture postgres, RedisFixture redis)
        : base(postgres, redis)
    {
        WithModule(services => services.AddTestAuthentication());
        WithSetting(AntispamSettings.PremoderatedPostsKey, "2");
    }
}

/// <summary>
/// E15-09 (ADR-0188): the first posts of a new account wait in the review queue seen by their author alone, with a note,
/// and are published with their first date once a moderator approves them; how many is a setting.
/// </summary>
public sealed class PremoderationApiTests(PremoderationApi api) : IClassFixture<PremoderationApi>, IAsyncLifetime
{
    private HttpClient _client = null!;
    private Guid _author;
    private Guid _moderator;
    private Guid _user;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        _author = await SaveConfirmedAccountAsync(1, "premoderation-author@example.com");
        _moderator = await SaveConfirmedAccountAsync(2, "premoderation-moderator@example.com");
        _user = await SaveConfirmedAccountAsync(3, "premoderation-user@example.com");
        await GrantAsync(_moderator, Roles.Moderator);
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task TheFirstPostWaitsSeenByItsAuthorAloneAndIsPublishedWithItsFirstDate()
    {
        var id = await DraftAsync("Первый пост", "Здравствуйте, это мой первый пост.");
        DateTimeOffset publishedAt;
        using (var published = await PublishAsync(id))
        {
            Assert.Equal(HttpStatusCode.OK, published.StatusCode);
            var view = await published.Content.ReadFromJsonAsync<JsonElement>(Ct);
            Assert.True(view.GetProperty("underReview").GetBoolean());
            Assert.True(view.GetProperty("premoderated").GetBoolean());
            publishedAt = view.GetProperty("publishedAt").GetDateTimeOffset();
        }

        // The author reads it with the note; another reader and a guest do not find it, nor do the feeds.
        var own = await ReadAsync(id, _author);
        Assert.True(own.GetProperty("premoderated").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(id, _user));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(id, null));
        Assert.DoesNotContain(id, await FreshFeedAsync());

        // A clean edit keeps it waiting, and the moderator decides on the new text.
        var edit = $$"""{"title": "Первый пост", "body": {{PostFactory.Body("Здравствуйте, это мой исправленный пост.")}}}""";
        using (var edited = await SendAsync(HttpMethod.Put, $"/api/v1/posts/{id}", _author, edit))
        {
            Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
            Assert.True((await edited.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("premoderated").GetBoolean());
        }

        var item = Assert.Single(await QueueAsync());
        Assert.Equal(id, item.GetProperty("contentId").GetGuid());
        Assert.Equal([SpamCheckRequest.PremoderationReason], item.GetProperty("reasons").EnumerateArray().Select(r => r.GetString()));
        Assert.Contains("исправленный", item.GetProperty("excerpt").GetString(), StringComparison.Ordinal);

        // Only a moderator decides.
        using (var refused = await DecideAsync(item, "approve", _user))
        {
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        }

        api.Time.Advance(TimeSpan.FromHours(3));
        using (var approved = await DecideAsync(item, "approve", _moderator))
        {
            Assert.Equal(HttpStatusCode.NoContent, approved.StatusCode);
        }

        var seen = await ReadAsync(id, _user);
        Assert.Equal(publishedAt, seen.GetProperty("publishedAt").GetDateTimeOffset());
        Assert.False(seen.GetProperty("premoderated").GetBoolean());
        Assert.False((await ReadAsync(id, _author)).GetProperty("premoderated").GetBoolean());
        Assert.Contains(id, await FreshFeedAsync());
    }

    [Fact]
    public async Task OnlyPostsThatPassedCountAndThePostsAfterThemGoStraight()
    {
        var first = await PublishedAsync("Первый", "Первый текст нового автора.");
        // The first still waits: the second is premoderated too, and so is the third while one of two is approved.
        var second = await PublishedAsync("Второй", "Второй текст нового автора.");
        Assert.True((await ReadAsync(second, _author)).GetProperty("premoderated").GetBoolean());
        await DecideAsync(first, "approve");
        var third = await PublishedAsync("Третий", "Третий текст нового автора.");
        Assert.True((await ReadAsync(third, _author)).GetProperty("premoderated").GetBoolean());

        // A post the moderator rejects is deleted and does not count.
        await DecideAsync(second, "reject");
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(second, _user));
        await DecideAsync(third, "approve");

        // Two posts passed: the author is no longer new.
        var fourth = await PublishedAsync("Четвёртый", "Четвёртый текст автора.");
        Assert.False((await ReadAsync(fourth, _author)).GetProperty("underReview").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(fourth, _user));
        Assert.Empty(await QueueAsync());
    }

    [Fact]
    public async Task ACommentOfANewAccountIsNotPremoderated()
    {
        var post = await PublishedAsync("Пост", "Текст поста.");
        await DecideAsync(post, "approve");

        using var comment = await SendAsync(
            HttpMethod.Post, $"/api/v1/posts/{post}/comments", _user, JsonSerializer.Serialize(new { text = "Первый комментарий" }));
        Assert.Equal(HttpStatusCode.Created, comment.StatusCode);
        Assert.False((await comment.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("underReview").GetBoolean());
        Assert.Empty(await QueueAsync());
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

    private async Task<Guid> DraftAsync(string title, string text)
    {
        var input = JsonSerializer.Serialize(new { title, body = JsonDocument.Parse(PostFactory.Body(text)).RootElement });
        using var created = await SendAsync(HttpMethod.Post, "/api/v1/posts", _author, input);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
    }

    private Task<HttpResponseMessage> PublishAsync(Guid post) =>
        SendAsync(HttpMethod.Post, $"/api/v1/posts/{post}/publish", _author);

    private async Task<Guid> PublishedAsync(string title, string text)
    {
        var id = await DraftAsync(title, text);
        using var published = await PublishAsync(id);
        Assert.Equal(HttpStatusCode.OK, published.StatusCode);
        return id;
    }

    private async Task<JsonElement> ReadAsync(Guid post, Guid? reader)
    {
        using var read = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{post}", reader);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        return await read.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private async Task<HttpStatusCode> StatusAsync(Guid post, Guid? reader)
    {
        using var read = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{post}", reader);
        return read.StatusCode;
    }

    private Task<HttpResponseMessage> DecideAsync(JsonElement item, string decision, Guid by) =>
        SendAsync(HttpMethod.Post, $"/api/v1/moderation/review/{item.GetProperty("id").GetGuid()}/{decision}", by);

    private async Task DecideAsync(Guid post, string decision)
    {
        var item = (await QueueAsync()).Single(i => i.GetProperty("contentId").GetGuid() == post);
        using var decided = await DecideAsync(item, decision, _moderator);
        Assert.Equal(HttpStatusCode.NoContent, decided.StatusCode);
    }

    private async Task<List<JsonElement>> QueueAsync()
    {
        using var response = await SendAsync(HttpMethod.Get, "/api/v1/moderation/review", _moderator);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return [.. (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("items").EnumerateArray()];
    }

    private async Task<List<Guid>> FreshFeedAsync() =>
        [.. (await _client.GetFromJsonAsync<JsonElement>("/api/v1/feeds/fresh?limit=50", Ct)).GetProperty("items")
            .EnumerateArray().Select(i => i.GetProperty("post").GetProperty("id").GetGuid())];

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
}
