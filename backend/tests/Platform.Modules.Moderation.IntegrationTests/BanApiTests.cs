using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Platform.Http;
using Platform.Modules.Blogs;
using Platform.Modules.Identity;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Moderation.Contracts;
using Platform.Modules.Posts;
using Platform.Testing.Api;
using Platform.Testing.Containers;

namespace Platform.Modules.Moderation.IntegrationTests;

/// <summary>
/// E15-05 (FR-MOD, ADR-0171) on a real database: a banned account only reads — its writes are refused with the term and
/// the reason, while reading, its settings and removing its own content stay open; a term ends the ban by itself; a
/// messaging ban holds apart from the general one; a moderator bans only an account below them; every ban and lift is
/// in the journal.
/// </summary>
public sealed class BanApiTests(ModerationApi api) : IClassFixture<ModerationApi>, IAsyncLifetime
{
    private HttpClient _client = null!;
    private Guid _member;
    private Guid _moderator;
    private Guid _otherModerator;
    private Guid _admin;
    private Guid _blog;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        _member = await SaveConfirmedAccountAsync(1, "ban-member@example.com");
        _moderator = await SaveConfirmedAccountAsync(2, "ban-moderator@example.com");
        _otherModerator = await SaveConfirmedAccountAsync(3, "ban-other-moderator@example.com");
        _admin = await SaveConfirmedAccountAsync(4, "ban-admin@example.com");
        var blog = Subsite.CreatePersonal(_moderator, api.Time.GetUtcNow());
        _blog = blog.Id;
        await api.SaveAsync<BlogsDbContext>(blog);
        await GrantAsync(_moderator, Roles.Moderator);
        await GrantAsync(_otherModerator, Roles.Moderator);
        await GrantAsync(_admin, Roles.Admin);
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task ABannedAccountOnlyReadsUntilTheBanIsLifted()
    {
        var post = await PublishedAsync();
        var until = api.Time.GetUtcNow().AddDays(7);

        using (var ban = await BanAsync(RestrictionKinds.General, _moderator, "spam", until, "Рассылка"))
        {
            Assert.Equal(HttpStatusCode.OK, ban.StatusCode);
        }

        using (var create = await SendAsync(HttpMethod.Post, "/api/v1/posts", _member, PostInput()))
        {
            Assert.Equal(HttpStatusCode.Forbidden, create.StatusCode);
            var problem = await create.Content.ReadFromJsonAsync<JsonElement>(Ct);
            Assert.Equal(AccountWrites.RestrictedCode, problem.GetProperty("code").GetString());
            Assert.Equal("general", problem.GetProperty("restriction").GetString());
            Assert.Equal(until, problem.GetProperty("until").GetDateTimeOffset());
            Assert.Equal("Спам и обман", problem.GetProperty("reason").GetString());
            Assert.Equal("Рассылка", problem.GetProperty("note").GetString());
        }

        foreach (var (method, path) in new[]
                 {
                     (HttpMethod.Post, $"/api/v1/posts/{post}/comments"),
                     (HttpMethod.Put, $"/api/v1/posts/{post}/reaction"),
                     (HttpMethod.Post, $"/api/v1/posts/{post}/reposts"),
                     (HttpMethod.Put, $"/api/v1/blogs/{_blog}/subscription"),
                     (HttpMethod.Post, "/api/v1/media/from-url"),
                 })
        {
            using var refused = await SendAsync(method, path, _member, "{}");
            Assert.Equal((path, HttpStatusCode.Forbidden), (path, refused.StatusCode));
            Assert.Equal(AccountWrites.RestrictedCode, await CodeOf(refused));
        }

        // Reading, the bookmarks and its own restrictions stay open.
        using (var read = await SendAsync(HttpMethod.Get, $"/api/v1/posts/{post}", _member))
        {
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        }

        using (var bookmark = await SendAsync(HttpMethod.Put, $"/api/v1/posts/{post}/bookmark", _member))
        {
            Assert.True(bookmark.IsSuccessStatusCode, bookmark.StatusCode.ToString());
        }

        var own = await OwnRestrictionsAsync(_member);
        var restriction = Assert.Single(own);
        Assert.Equal(("general", "spam", "Спам и обман"), (
            restriction.GetProperty("kind").GetString(),
            restriction.GetProperty("reason").GetString(),
            restriction.GetProperty("reasonTitle").GetString()));

        using (var lift = await SendAsync(
                   HttpMethod.Delete, BansPath(_member) + "/general", _moderator))
        {
            Assert.Equal(HttpStatusCode.NoContent, lift.StatusCode);
        }

        // The lift drops the cached bans at once.
        using (var create = await SendAsync(HttpMethod.Post, "/api/v1/posts", _member, PostInput()))
        {
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        }

        Assert.Empty(await OwnRestrictionsAsync(_member));
        var journal = await JournalAsync(_member);
        Assert.Equal(["lifted", "applied"], journal.Select(e => e.GetProperty("action").GetString()));
        Assert.All(journal, e => Assert.Equal("ban_general", e.GetProperty("kind").GetString()));
        Assert.Equal(JsonValueKind.Null, journal[1].GetProperty("postId").ValueKind);
        Assert.Equal(until, journal[1].GetProperty("until").GetDateTimeOffset());
        Assert.Equal("spam", journal[1].GetProperty("reason").GetString());
    }

    [Fact]
    public async Task ABannedAccountStillDeletesItsOwnPost()
    {
        var post = await PublishedAsync();
        using (var ban = await BanAsync(RestrictionKinds.General, _moderator, "abuse", null))
        {
            Assert.Equal(HttpStatusCode.OK, ban.StatusCode);
            Assert.Equal(JsonValueKind.Null, (await ban.Content.ReadFromJsonAsync<JsonElement>(Ct))
                .GetProperty("until").ValueKind);
        }

        using var delete = await SendAsync(HttpMethod.Delete, $"/api/v1/posts/{post}", _member);

        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
    }

    [Fact]
    public async Task ABanEndsByItselfWhenItsTermComes()
    {
        using (var ban = await BanAsync(RestrictionKinds.General, _moderator, "spam", api.Time.GetUtcNow().AddHours(1)))
        {
            Assert.Equal(HttpStatusCode.OK, ban.StatusCode);
        }

        using (var refused = await SendAsync(HttpMethod.Post, "/api/v1/posts", _member, PostInput()))
        {
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        }

        api.Time.Advance(TimeSpan.FromMinutes(61));

        // The cached bans still carry the term, and the term is compared with the clock on every check.
        using (var create = await SendAsync(HttpMethod.Post, "/api/v1/posts", _member, PostInput()))
        {
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        }

        Assert.Empty(await OwnRestrictionsAsync(_member));
        using var lift = await SendAsync(HttpMethod.Delete, BansPath(_member) + "/general", _moderator);
        Assert.Equal(HttpStatusCode.NotFound, lift.StatusCode);
    }

    [Fact]
    public async Task AMessagingBanHoldsApartFromTheGeneralOne()
    {
        using (var ban = await BanAsync(RestrictionKinds.Messages, _moderator, "abuse", null))
        {
            Assert.Equal(HttpStatusCode.OK, ban.StatusCode);
        }

        // The account still writes posts: only the messages are closed to it.
        using (var create = await SendAsync(HttpMethod.Post, "/api/v1/posts", _member, PostInput()))
        {
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        }

        await using (var scope = api.Services.CreateAsyncScope())
        {
            var restrictions = scope.ServiceProvider.GetRequiredService<IAccountRestrictions>();
            Assert.Null(await restrictions.ContentBlockedAsync(_member, Ct));
            Assert.Equal("messages", (await restrictions.MessagesBlockedAsync(_member, Ct))?.Kind);
            Assert.Null(await restrictions.MessagesBlockedAsync(_otherModerator, Ct));
        }

        using (var general = await BanAsync(RestrictionKinds.General, _moderator, "spam", null))
        {
            Assert.Equal(HttpStatusCode.OK, general.StatusCode);
        }

        using (var lift = await SendAsync(HttpMethod.Delete, BansPath(_member) + "/messages", _moderator))
        {
            Assert.Equal(HttpStatusCode.NoContent, lift.StatusCode);
        }

        // Lifting the messaging ban leaves the general one, which closes the messages too.
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var restrictions = scope.ServiceProvider.GetRequiredService<IAccountRestrictions>();
            Assert.Equal("general", (await restrictions.MessagesBlockedAsync(_member, Ct))?.Kind);
        }

        using var bans = await SendAsync(HttpMethod.Get, BansPath(_member), _moderator);
        Assert.Equal(["general"], (await bans.Content.ReadFromJsonAsync<JsonElement>(Ct)).EnumerateArray()
            .Select(b => b.GetProperty("kind").GetString()));
    }

    [Fact]
    public async Task ANewBanReplacesTheOldOneOfItsKind()
    {
        using (var first = await BanAsync(RestrictionKinds.General, _moderator, "spam", api.Time.GetUtcNow().AddDays(1)))
        {
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        }

        using (var second = await BanAsync(RestrictionKinds.General, _moderator, "abuse", null))
        {
            Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        }

        var restriction = Assert.Single(await OwnRestrictionsAsync(_member));
        Assert.Equal(("abuse", JsonValueKind.Null), (
            restriction.GetProperty("reason").GetString(), restriction.GetProperty("until").ValueKind));
        Assert.Equal(["applied", "applied"], (await JournalAsync(_member)).Select(e => e.GetProperty("action").GetString()));
    }

    [Fact]
    public async Task OnlyAnAccountBelowTheModeratorIsBannedAndOnlyWithTheRightAndAGoodRequest()
    {
        using (var user = await SendAsync(
                   HttpMethod.Put, BansPath(_otherModerator) + "/general", _member, BanBody("spam", null)))
        {
            Assert.Equal(HttpStatusCode.Forbidden, user.StatusCode);
        }

        foreach (var (target, by) in new[] { (_otherModerator, _moderator), (_admin, _moderator), (_moderator, _moderator) })
        {
            using var outranked = await SendAsync(HttpMethod.Put, BansPath(target) + "/general", by, BanBody("spam", null));
            Assert.Equal(HttpStatusCode.Forbidden, outranked.StatusCode);
            Assert.Equal(ModerationEndpoints.OutrankedCode, await CodeOf(outranked));
        }

        using (var byAdmin = await SendAsync(
                   HttpMethod.Put, BansPath(_moderator) + "/messages", _admin, BanBody("abuse", null)))
        {
            Assert.Equal(HttpStatusCode.OK, byAdmin.StatusCode);
        }

        using (var missing = await SendAsync(
                   HttpMethod.Put, BansPath(Guid.CreateVersion7()) + "/general", _moderator, BanBody("spam", null)))
        {
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }

        using (var past = await SendAsync(
                   HttpMethod.Put, BansPath(_member) + "/general", _moderator,
                   BanBody("spam", api.Time.GetUtcNow().AddMinutes(-1))))
        {
            Assert.Equal(HttpStatusCode.BadRequest, past.StatusCode);
        }

        using (var badReason = await SendAsync(
                   HttpMethod.Put, BansPath(_member) + "/general", _moderator, BanBody("nonsense", null)))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badReason.StatusCode);
        }

        using var guest = await SendAsync(HttpMethod.Get, "/api/v1/moderation/me/restrictions", null);
        Assert.Equal(HttpStatusCode.Unauthorized, guest.StatusCode);
    }

    private static string BansPath(Guid account) => $"/api/v1/moderation/accounts/{account}/bans";

    private static string BanBody(string reason, DateTimeOffset? until, string? note = null) =>
        JsonSerializer.Serialize(new { reason, note, until });

    private static string PostInput() =>
        $$"""{"blogId": null, "title": "Пост", "body": {{PostFactory.Body("Текст.")}}}""";

    private async Task<HttpResponseMessage> BanAsync(
        string kind, Guid by, string reason, DateTimeOffset? until, string? note = null) =>
        await SendAsync(HttpMethod.Put, BansPath(_member) + "/" + kind, by, BanBody(reason, until, note));

    private async Task<List<JsonElement>> OwnRestrictionsAsync(Guid account)
    {
        using var response = await SendAsync(HttpMethod.Get, "/api/v1/moderation/me/restrictions", account);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return [.. (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).EnumerateArray()];
    }

    private async Task<List<JsonElement>> JournalAsync(Guid account)
    {
        using var response = await SendAsync(HttpMethod.Get, $"/api/v1/moderation/journal?accountId={account}", _admin);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return [.. (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).EnumerateArray()];
    }

    private async Task<Guid> PublishedAsync()
    {
        using var created = await SendAsync(HttpMethod.Post, "/api/v1/posts", _member, PostInput());
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        using var published = await SendAsync(HttpMethod.Post, $"/api/v1/posts/{id}/publish", _member);
        Assert.Equal(HttpStatusCode.OK, published.StatusCode);
        return id;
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
