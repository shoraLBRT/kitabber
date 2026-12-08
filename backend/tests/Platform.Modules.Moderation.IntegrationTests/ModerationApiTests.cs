using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using MassTransit;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Platform.Modules.Blogs;
using Platform.Modules.Identity;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Moderation.Contracts;
using Platform.Modules.Posts;
using Platform.Testing.Api;
using Platform.Testing.Containers;

namespace Platform.Modules.Moderation.IntegrationTests;

/// <summary>The whole API host with the test sign-in: the roles are read from the database as in production.</summary>
public sealed class ModerationApi : IntegrationApiFactory
{
    public ModerationApi(PostgresFixture postgres, RedisFixture redis)
        : base(postgres, redis) => WithModule(services => services.AddTestAuthentication());

    // The set of reactions comes with its migration: a comment under a sanction keeps its rating (ADR-0225).
    protected override IEnumerable<string> KeepTables => ["reactions.reaction_set"];
}

/// <summary>
/// E15-04 (FR-MOD, ADR-0169) on a real database: each sanction of a post — out of the feeds, out of the topic, taken
/// off, deleted — does what it says, is written to the journal and announced to the author with the reason, and is
/// lifted again with the same; the final deletion is an admin's and is not lifted; the rights of the matrix guard every
/// address; a bad reason is refused; and the journal is not rewritten.
/// </summary>
public sealed class ModerationApiTests(ModerationApi api) : IClassFixture<ModerationApi>, IAsyncLifetime
{
    private HttpClient _client = null!;
    private Guid _author;
    private Guid _moderator;
    private Guid _admin;
    private Guid _user;
    private Guid _personalBlog;
    private Guid _topic;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        _author = await SaveConfirmedAccountAsync(1, "moderation-author@example.com");
        _moderator = await SaveConfirmedAccountAsync(2, "moderation-moderator@example.com");
        _admin = await SaveConfirmedAccountAsync(3, "moderation-admin@example.com");
        _user = await SaveConfirmedAccountAsync(4, "moderation-user@example.com");
        var now = api.Time.GetUtcNow();
        var personal = Subsite.CreatePersonal(_author, now);
        var topic = Subsite.CreateTopic("Кошки", "cats", _user, now);
        _personalBlog = personal.Id;
        _topic = topic.Id;
        await api.SaveAsync<BlogsDbContext>(personal, topic);
        await GrantAsync(_moderator, Roles.Moderator);
        await GrantAsync(_admin, Roles.Admin);
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task FeedExclusionTakesThePostOutOfTheFeedsAndKeepsItsLinkUntilLifted()
    {
        var id = await PublishedAsync(null);
        Assert.Contains(id, await FreshFeedAsync());

        using var put = await PutAsync(id, SanctionKinds.FeedExclusion, _moderator, "spam", "  Рекламная рассылка  ");

        Assert.Equal(HttpStatusCode.Created, put.StatusCode);
        var sanction = await put.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(("feed_exclusion", "spam", "Рекламная рассылка"), (
            sanction.GetProperty("kind").GetString(),
            sanction.GetProperty("reason").GetString(),
            sanction.GetProperty("note").GetString()));
        Assert.DoesNotContain(id, await FreshFeedAsync());
        using (var read = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{id}", null))
        {
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        }

        using var holding = await SendAsync(HttpMethod.Get, SanctionsPath(id), _moderator);
        Assert.Single((await holding.Content.ReadFromJsonAsync<JsonElement>(Ct)).EnumerateArray());

        using var lift = await SendAsync(HttpMethod.Delete, SanctionsPath(id) + "/feed_exclusion", _moderator);

        Assert.Equal(HttpStatusCode.NoContent, lift.StatusCode);
        Assert.Contains(id, await FreshFeedAsync());
        var journal = await JournalAsync(id);
        Assert.Equal(["lifted", "applied"], journal.Select(e => e.GetProperty("action").GetString()));
        Assert.All(journal, e => Assert.Equal(_moderator, e.GetProperty("actorAccountId").GetGuid()));
        Assert.Equal("spam", journal[1].GetProperty("reason").GetString());
    }

    [Fact]
    public async Task UnpublishingHoldsTheDraftUntilLiftedAndLiftingPublishesItAgain()
    {
        var id = await PublishedAsync(null);

        using (var put = await PutAsync(id, SanctionKinds.Unpublishing, _moderator, "abuse"))
        {
            Assert.Equal(HttpStatusCode.Created, put.StatusCode);
        }

        using (var gone = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{id}", _user))
        {
            Assert.Equal(HttpStatusCode.Gone, gone.StatusCode);
        }

        using (var republish = await SendAsync(HttpMethod.Post, $"/api/v1/posts/{id}/publish", _author))
        {
            Assert.Equal(HttpStatusCode.Conflict, republish.StatusCode);
            Assert.Equal(PostEndpoints.HeldByModerationCode, await CodeOf(republish));
        }

        using (var lift = await SendAsync(HttpMethod.Delete, SanctionsPath(id) + "/unpublishing", _moderator))
        {
            Assert.Equal(HttpStatusCode.NoContent, lift.StatusCode);
        }

        using var read = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{id}", _user);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal("published", (await read.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("status").GetString());
        Assert.Contains(id, await FreshFeedAsync());
    }

    [Fact]
    public async Task DeletionHidesThePostUntilLifted()
    {
        var id = await PublishedAsync(null);

        using (var put = await PutAsync(id, SanctionKinds.Deletion, _moderator, "illegal"))
        {
            Assert.Equal(HttpStatusCode.Created, put.StatusCode);
        }

        using (var gone = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{id}", _author))
        {
            Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
        }

        Assert.DoesNotContain(id, await FreshFeedAsync());
        using (var again = await PutAsync(id, SanctionKinds.FeedExclusion, _moderator, "spam"))
        {
            Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
            Assert.Equal(ModerationEndpoints.PostDeletedCode, await CodeOf(again));
        }

        using (var lift = await SendAsync(HttpMethod.Delete, SanctionsPath(id) + "/deletion", _moderator))
        {
            Assert.Equal(HttpStatusCode.NoContent, lift.StatusCode);
        }

        using var read = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{id}", _user);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Contains(id, await FreshFeedAsync());
    }

    [Fact]
    public async Task TopicRemovalMovesThePostToThePersonalBlogAndBarsTheWayBackUntilLifted()
    {
        var id = await PublishedAsync(_topic);
        var personal = await PublishedAsync(null);

        using (var put = await PutAsync(id, SanctionKinds.TopicRemoval, _moderator, "other", "Не по теме"))
        {
            Assert.Equal(HttpStatusCode.Created, put.StatusCode);
            Assert.Equal(_topic, (await put.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("fromBlogId").GetGuid());
        }

        var moved = await ReadAsync(id, _author);
        Assert.Equal(_personalBlog, moved.GetProperty("blogId").GetGuid());
        var edit = $$"""{"blogId": "{{_topic}}", "title": "Назад", "body": {{PostFactory.Body("Текст.")}}}""";
        using (var back = await SendAsync(HttpMethod.Put, $"/api/v1/posts/{id}", _author, edit))
        {
            Assert.Equal(HttpStatusCode.Conflict, back.StatusCode);
            Assert.Equal(PostEndpoints.BlogBarredCode, await CodeOf(back));
        }

        using (var notInTopic = await PutAsync(personal, SanctionKinds.TopicRemoval, _moderator, "spam"))
        {
            Assert.Equal(HttpStatusCode.Conflict, notInTopic.StatusCode);
            Assert.Equal(ModerationEndpoints.NotInTopicCode, await CodeOf(notInTopic));
        }

        using (var lift = await SendAsync(HttpMethod.Delete, SanctionsPath(id) + "/topic_removal", _moderator))
        {
            Assert.Equal(HttpStatusCode.NoContent, lift.StatusCode);
        }

        Assert.Equal(_topic, (await ReadAsync(id, _author)).GetProperty("blogId").GetGuid());
    }

    [Fact]
    public async Task PurgeIsAnAdminsAndCannotBeLifted()
    {
        var id = await PublishedAsync(null);
        (await PutAsync(id, SanctionKinds.Deletion, _moderator, "illegal")).Dispose();

        using (var byModerator = await SendAsync(HttpMethod.Post, $"/api/v1/moderation/posts/{id}/purge", _moderator,
            """{"reason": "illegal"}"""))
        {
            Assert.Equal(HttpStatusCode.Forbidden, byModerator.StatusCode);
        }

        using (var purge = await SendAsync(HttpMethod.Post, $"/api/v1/moderation/posts/{id}/purge", _admin,
            """{"reason": "illegal", "note": "По требованию закона"}"""))
        {
            Assert.Equal(HttpStatusCode.NoContent, purge.StatusCode);
        }

        using (var lift = await SendAsync(HttpMethod.Delete, SanctionsPath(id) + "/deletion", _admin))
        {
            Assert.Equal(HttpStatusCode.NotFound, lift.StatusCode);
            Assert.Equal(ModerationEndpoints.NotAppliedCode, await CodeOf(lift));
        }

        using (var gone = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{id}", _author))
        {
            Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
        }

        await using var connection = new NpgsqlConnection(api.DatabaseConnectionString);
        await connection.OpenAsync(Ct);
        await using var text = new NpgsqlCommand($"SELECT title IS NULL AND body::text NOT LIKE '%Текст%' FROM posts.posts WHERE id = '{id}'", connection);
        Assert.Equal(true, await text.ExecuteScalarAsync(Ct));
        await using var versions = new NpgsqlCommand($"SELECT count(*) FROM posts.post_versions WHERE post_id = '{id}'", connection);
        Assert.Equal(0L, await versions.ExecuteScalarAsync(Ct));
        Assert.Equal("purge", (await JournalAsync(id))[0].GetProperty("kind").GetString());
    }

    [Fact]
    public async Task EveryAddressNeedsItsRightAndAGoodReason()
    {
        var id = await PublishedAsync(null);
        var body = """{"reason": "spam"}""";

        foreach (var kind in SanctionKinds.Reversible)
        {
            using var guest = await SendAsync(HttpMethod.Post, SanctionsPath(id) + "/" + kind, null, body);
            Assert.Equal(HttpStatusCode.Unauthorized, guest.StatusCode);
            using var user = await SendAsync(HttpMethod.Post, SanctionsPath(id) + "/" + kind, _user, body);
            Assert.Equal(HttpStatusCode.Forbidden, user.StatusCode);
            using var lift = await SendAsync(HttpMethod.Delete, SanctionsPath(id) + "/" + kind, _author);
            Assert.Equal(HttpStatusCode.Forbidden, lift.StatusCode);
        }

        using (var journal = await SendAsync(HttpMethod.Get, "/api/v1/moderation/journal", _moderator))
        {
            Assert.Equal(HttpStatusCode.Forbidden, journal.StatusCode);
        }

        foreach (var bad in new[] { """{"reason": "unknown"}""", """{"reason": "other"}""", "{}" })
        {
            using var refused = await SendAsync(HttpMethod.Post, SanctionsPath(id) + "/feed_exclusion", _moderator, bad);
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        }

        (await PutAsync(id, SanctionKinds.FeedExclusion, _moderator, "spam")).Dispose();
        using (var twice = await PutAsync(id, SanctionKinds.FeedExclusion, _admin, "spam"))
        {
            Assert.Equal(HttpStatusCode.Conflict, twice.StatusCode);
            Assert.Equal(ModerationEndpoints.AlreadyAppliedCode, await CodeOf(twice));
        }

        using (var unknown = await PutAsync(Guid.NewGuid(), SanctionKinds.Deletion, _moderator, "spam"))
        {
            Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        }

        using var reasons = await SendAsync(HttpMethod.Get, "/api/v1/moderation/reasons", _moderator);
        Assert.Equal(
            SanctionReasons.All.Select(r => r.Code),
            (await reasons.Content.ReadFromJsonAsync<JsonElement>(Ct)).EnumerateArray()
                .Select(r => r.GetProperty("code").GetString()));
    }

    [Fact]
    public async Task TheAuthorIsToldOfASanctionWithItsReasonAndOfItsLift()
    {
        var sanctioned = new ConcurrentQueue<PostSanctioned>();
        var lifted = new ConcurrentQueue<PostSanctionLifted>();
        var endpoint = api.Services.GetRequiredService<IReceiveEndpointConnector>().ConnectReceiveEndpoint(
            $"moderation-tests-{Guid.NewGuid():N}",
            (_, e) =>
            {
                e.Handler<PostSanctioned>(c =>
                {
                    sanctioned.Enqueue(c.Message);
                    return Task.CompletedTask;
                });
                e.Handler<PostSanctionLifted>(c =>
                {
                    lifted.Enqueue(c.Message);
                    return Task.CompletedTask;
                });
            });
        await endpoint.Ready;
        try
        {
            var id = await PublishedAsync(null);
            (await PutAsync(id, SanctionKinds.FeedExclusion, _moderator, "spam", "Ссылки на казино")).Dispose();
            (await SendAsync(HttpMethod.Delete, SanctionsPath(id) + "/feed_exclusion", _moderator)).Dispose();

            var deadline = DateTime.UtcNow.AddSeconds(30);
            while ((sanctioned.IsEmpty || lifted.IsEmpty) && DateTime.UtcNow < deadline)
            {
                await Task.Delay(100, Ct);
            }

            var put = Assert.Single(sanctioned);
            Assert.Equal((id, _author, "feed_exclusion", "Спам и обман", "Ссылки на казино", "4"),
                (put.PostId, put.AuthorAccountId, put.Kind, put.Reason, put.Note, put.Rule));
            var off = Assert.Single(lifted);
            Assert.Equal((put.SanctionId, id, _author), (off.SanctionId, off.PostId, off.AuthorAccountId));
        }
        finally
        {
            await endpoint.StopAsync(Ct);
        }
    }

    [Fact]
    public async Task TheJournalIsNotRewritten()
    {
        var id = await PublishedAsync(null);
        (await PutAsync(id, SanctionKinds.FeedExclusion, _moderator, "spam")).Dispose();

        await using var connection = new NpgsqlConnection(api.DatabaseConnectionString);
        await connection.OpenAsync(Ct);
        await using var update = new NpgsqlCommand("UPDATE moderation.journal SET reason = 'abuse'", connection);

        await Assert.ThrowsAsync<PostgresException>(() => update.ExecuteNonQueryAsync(Ct));
        Assert.Equal("spam", (await JournalAsync(id))[0].GetProperty("reason").GetString());
    }

    private static string SanctionsPath(Guid post) => $"/api/v1/moderation/posts/{post}/sanctions";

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

    private async Task<HttpResponseMessage> PutAsync(Guid post, string kind, Guid by, string reason, string? note = null) =>
        await SendAsync(HttpMethod.Post, SanctionsPath(post) + "/" + kind, by,
            JsonSerializer.Serialize(new { reason, note }));

    private async Task<JsonElement> ReadAsync(Guid id, Guid? account)
    {
        using var response = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{id}", account);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private async Task<List<JsonElement>> JournalAsync(Guid post)
    {
        using var response = await SendAsync(HttpMethod.Get, $"/api/v1/moderation/journal?postId={post}", _admin);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return [.. (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).EnumerateArray()];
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

    private static async Task<string?> CodeOf(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("code").GetString();
}
