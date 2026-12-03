using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Npgsql;
using Platform.Modules.Blogs;
using Platform.Modules.Blogs.Topics;
using Platform.Modules.Identity;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Moderation.Contracts;
using Platform.Modules.Posts;
using Platform.Testing.Api;

namespace Platform.Modules.Moderation.IntegrationTests;

/// <summary>
/// E11-09 (FR-TOPIC, ADR-0186) on a real database: the owner and the appointed moderators of a topic remove a post from
/// it and pin posts at its top, and lift both; the server refuses them in any other topic and while banned; a platform
/// moderator does it in every topic; every action is a line of the moderators' journal with the topic.
/// </summary>
public sealed class TopicModerationApiTests(ModerationApi api) : IClassFixture<ModerationApi>, IAsyncLifetime
{
    private HttpClient _client = null!;
    private Guid _author;
    private Guid _owner;
    private Guid _topicModerator;
    private Guid _outsider;
    private Guid _moderator;
    private Guid _admin;
    private Guid _topic;
    private Guid _otherTopic;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        _author = await SaveConfirmedAccountAsync(1, "topic-author@example.com");
        _owner = await SaveConfirmedAccountAsync(2, "topic-owner@example.com");
        _topicModerator = await SaveConfirmedAccountAsync(3, "topic-moderator@example.com");
        _outsider = await SaveConfirmedAccountAsync(4, "topic-outsider@example.com");
        _moderator = await SaveConfirmedAccountAsync(5, "platform-moderator@example.com");
        _admin = await SaveConfirmedAccountAsync(6, "platform-admin@example.com");
        var now = api.Time.GetUtcNow();
        var personal = Subsite.CreatePersonal(_author, now);
        var topic = Subsite.CreateTopic("Кошки", "cats", _owner, now);
        var other = Subsite.CreateTopic("Собаки", "dogs", _outsider, now);
        _topic = topic.Id;
        _otherTopic = other.Id;
        await api.SaveAsync<BlogsDbContext>(personal, topic, other);
        await api.SaveAsync<BlogsDbContext>(
            new TopicModerator { SubsiteId = _topic, AccountId = _topicModerator, AppointedAt = now });
        await GrantAsync(_moderator, Roles.Moderator);
        await GrantAsync(_admin, Roles.Admin);
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task ATopicModeratorRemovesAPostFromTheTopicAndLiftsItWithTheTopicInTheJournal()
    {
        var id = await PublishedAsync(_topic);

        using (var put = await RemoveAsync(id, _topicModerator, "other", "Не по теме"))
        {
            Assert.Equal(HttpStatusCode.Created, put.StatusCode);
        }

        Assert.NotEqual(_topic, (await ReadAsync(id)).GetProperty("blogId").GetGuid());
        using (var lift = await SendAsync(HttpMethod.Delete, SanctionPath(id), _owner))
        {
            Assert.Equal(HttpStatusCode.NoContent, lift.StatusCode);
        }

        Assert.Equal(_topic, (await ReadAsync(id)).GetProperty("blogId").GetGuid());
        var journal = await TopicJournalAsync(_topic);
        Assert.Equal(
            [("lifted", "topic_removal", _owner), ("applied", "topic_removal", _topicModerator)],
            journal.Select(e => (
                e.GetProperty("action").GetString(),
                e.GetProperty("kind").GetString(),
                e.GetProperty("actorAccountId").GetGuid())));
        Assert.All(journal, e => Assert.Equal(id, e.GetProperty("postId").GetGuid()));
        Assert.Equal("Не по теме", journal[1].GetProperty("note").GetString());
    }

    [Fact]
    public async Task OutsideTheirTopicTheServerRefusesThem()
    {
        var elsewhere = await PublishedAsync(_otherTopic);
        var personal = await PublishedAsync(null);

        foreach (var (post, by) in new[] { (elsewhere, _topicModerator), (elsewhere, _owner), (personal, _owner) })
        {
            using var remove = await RemoveAsync(post, by, "spam");
            Assert.Equal(HttpStatusCode.Forbidden, remove.StatusCode);
            Assert.Equal(ModerationEndpoints.NotTopicStaffCode, await CodeOf(remove));
            using var pin = await SendAsync(HttpMethod.Put, PinPath(post), by);
            Assert.Equal(HttpStatusCode.Forbidden, pin.StatusCode);
            using var unpin = await SendAsync(HttpMethod.Delete, PinPath(post), by);
            Assert.Equal(HttpStatusCode.Forbidden, unpin.StatusCode);
        }

        using (var guest = await SendAsync(HttpMethod.Put, PinPath(elsewhere), null))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, guest.StatusCode);
        }

        // Removed by a platform moderator: the topic moderator of the other topic does not lift it.
        (await RemoveAsync(elsewhere, _moderator, "spam")).Dispose();
        using (var lift = await SendAsync(HttpMethod.Delete, SanctionPath(elsewhere), _topicModerator))
        {
            Assert.Equal(HttpStatusCode.Forbidden, lift.StatusCode);
        }

        Assert.Single(await TopicJournalAsync(_otherTopic));
        Assert.Empty(await TopicJournalAsync(_topic));
    }

    [Fact]
    public async Task ATopicModeratorPinsPostsAtTheTopOfTheTopicOneAtATime()
    {
        var first = await PublishedAsync(_topic);
        var second = await PublishedAsync(_topic);

        using (var pin = await SendAsync(HttpMethod.Put, PinPath(first), _topicModerator))
        {
            Assert.Equal(HttpStatusCode.NoContent, pin.StatusCode);
        }

        Assert.Equal(first, (await TopicFeedAsync())[0]);
        Assert.NotEqual(JsonValueKind.Null, (await ReadAsync(first)).GetProperty("pinnedAt").ValueKind);

        // The author does not take a topic's pin off: it is the topic moderators'.
        using (var byAuthor = await SendAsync(HttpMethod.Delete, $"/api/v1/posts/{first}/pin", _author))
        {
            Assert.Equal(HttpStatusCode.Forbidden, byAuthor.StatusCode);
        }

        using (var other = await SendAsync(HttpMethod.Put, PinPath(second), _owner))
        {
            Assert.Equal(HttpStatusCode.NoContent, other.StatusCode);
        }

        Assert.Equal(JsonValueKind.Null, (await ReadAsync(first)).GetProperty("pinnedAt").ValueKind);
        Assert.Equal(second, (await TopicFeedAsync())[0]);
        using (var again = await SendAsync(HttpMethod.Put, PinPath(second), _owner))
        {
            Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
        }

        using (var unpin = await SendAsync(HttpMethod.Delete, PinPath(second), _topicModerator))
        {
            Assert.Equal(HttpStatusCode.NoContent, unpin.StatusCode);
        }

        Assert.Equal(JsonValueKind.Null, (await ReadAsync(second)).GetProperty("pinnedAt").ValueKind);
        var journal = await TopicJournalAsync(_topic);
        Assert.Equal(
            [("lifted", second, _topicModerator), ("applied", second, _owner), ("applied", first, _topicModerator)],
            journal.Select(e => (
                e.GetProperty("action").GetString(),
                e.GetProperty("postId").GetGuid(),
                e.GetProperty("actorAccountId").GetGuid())));
        Assert.All(journal, e => Assert.Equal("topic_pin", e.GetProperty("kind").GetString()));
    }

    [Fact]
    public async Task APlatformModeratorActsInEveryTopicAndOnlyPostsInATopicArePinned()
    {
        var elsewhere = await PublishedAsync(_otherTopic);
        var personal = await PublishedAsync(null);

        using (var pin = await SendAsync(HttpMethod.Put, PinPath(elsewhere), _moderator))
        {
            Assert.Equal(HttpStatusCode.NoContent, pin.StatusCode);
        }

        using (var notInTopic = await SendAsync(HttpMethod.Put, PinPath(personal), _moderator))
        {
            Assert.Equal(HttpStatusCode.Conflict, notInTopic.StatusCode);
            Assert.Equal(ModerationEndpoints.NotInTopicCode, await CodeOf(notInTopic));
        }

        using (var unknown = await SendAsync(HttpMethod.Put, PinPath(Guid.NewGuid()), _topicModerator))
        {
            Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        }

        Assert.Equal(elsewhere, (await TopicFeedAsync(_otherTopic))[0]);
    }

    [Fact]
    public async Task ABannedTopicModeratorIsRefusedAndTheReasonsAreOpenToThem()
    {
        var id = await PublishedAsync(_topic);
        using (var reasons = await SendAsync(HttpMethod.Get, "/api/v1/moderation/reasons", _topicModerator))
        {
            Assert.Equal(HttpStatusCode.OK, reasons.StatusCode);
            Assert.Equal(
                SanctionReasons.All.Select(r => r.Code),
                (await reasons.Content.ReadFromJsonAsync<JsonElement>(Ct)).EnumerateArray()
                    .Select(r => r.GetProperty("code").GetString()));
        }

        using (var ban = await SendAsync(HttpMethod.Put, $"/api/v1/moderation/accounts/{_topicModerator}/bans/general",
            _moderator, """{"reason": "abuse"}"""))
        {
            Assert.Equal(HttpStatusCode.OK, ban.StatusCode);
        }

        using var pin = await SendAsync(HttpMethod.Put, PinPath(id), _topicModerator);
        Assert.Equal(HttpStatusCode.Forbidden, pin.StatusCode);
        using var remove = await RemoveAsync(id, _topicModerator, "spam");
        Assert.Equal(HttpStatusCode.Forbidden, remove.StatusCode);
    }

    private static string SanctionPath(Guid post) =>
        $"/api/v1/moderation/posts/{post}/sanctions/{SanctionKinds.TopicRemoval}";

    private static string PinPath(Guid post) => $"/api/v1/moderation/posts/{post}/topic-pin";

    private async Task<HttpResponseMessage> RemoveAsync(Guid post, Guid by, string reason, string? note = null) =>
        await SendAsync(HttpMethod.Post, SanctionPath(post), by, JsonSerializer.Serialize(new { reason, note }));

    private async Task<List<JsonElement>> TopicJournalAsync(Guid topic)
    {
        using var response = await SendAsync(HttpMethod.Get, $"/api/v1/moderation/journal?topicId={topic}", _admin);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return [.. (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).EnumerateArray()];
    }

    private async Task<List<Guid>> TopicFeedAsync(Guid? topic = null) =>
        [.. (await _client.GetFromJsonAsync<JsonElement>($"/api/v1/feeds/blogs/{topic ?? _topic}?limit=20", Ct))
            .GetProperty("items").EnumerateArray().Select(i => i.GetProperty("post").GetProperty("id").GetGuid())];

    private async Task<JsonElement> ReadAsync(Guid id)
    {
        using var response = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{id}", _author);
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

    private async Task<Guid> PublishedAsync(Guid? blog)
    {
        var blogId = blog is { } b ? $"\"{b}\"" : "null";
        var input = $$"""{"blogId": {{blogId}}, "title": "Пост", "body": {{PostFactory.Body("Текст.")}}}""";
        using var created = await SendAsync(HttpMethod.Post, "/api/v1/posts", _author, input);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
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
