using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Platform.Modules.Blogs;
using Platform.Modules.Identity;
using Platform.Modules.Identity.Access;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Identity.SignIn;
using Platform.Testing.Api;
using Platform.Testing.Containers;

namespace Platform.Modules.Moderation.IntegrationTests;

/// <summary>
/// E15-11 (FR-MOD, ADR-0174) on a real database: the staff find accounts by nickname, name, id and — only with the right
/// to personal data — by email, page through them; the user card shows the profile, the roles, the bans and the history
/// of sanctions and roles, but no personal data; that data is answered only to an admin who gives a reason, and every
/// view is in an append-only journal; only an admin grants a role.
/// </summary>
public sealed class AdminAccountApiTests(ModerationApi api) : IClassFixture<ModerationApi>, IAsyncLifetime
{
    private const string _accounts = "/api/v1/admin/accounts";

    private HttpClient _client = null!;
    private Guid _member;
    private Guid _moderator;
    private Guid _admin;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        _member = await SaveAccountAsync(1, "Card-Member@example.com", "alice", "Алиса Ромашкина");
        _moderator = await SaveAccountAsync(2, "card-moderator@example.com", "moder", "Модератор");
        _admin = await SaveAccountAsync(3, "card-admin@example.com", "boss", "Админ");
        await GrantAsync(_moderator, Roles.Moderator);
        await GrantAsync(_admin, Roles.Admin);
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task AModeratorFindsAccountsByNicknameNameAndId()
    {
        var byNickname = await ItemsAsync($"{_accounts}?q=%40ali", _moderator);
        Assert.Equal([_member], byNickname.Select(IdOf));
        var profile = byNickname[0].GetProperty("profile");
        Assert.Equal(("alice", "Алиса Ромашкина"), (
            profile.GetProperty("nickname").GetString(), profile.GetProperty("name").GetString()));
        Assert.Equal(AccountStatuses.Active, byNickname[0].GetProperty("status").GetString());

        Assert.Equal([_member], (await ItemsAsync($"{_accounts}?q=Ромашк", _moderator)).Select(IdOf));
        Assert.Equal([_moderator], (await ItemsAsync($"{_accounts}?q={_moderator}", _moderator)).Select(IdOf));
        Assert.Empty(await ItemsAsync($"{_accounts}?q=nobody", _moderator));
        Assert.Empty(await ItemsAsync($"{_accounts}?q={Guid.NewGuid()}", _moderator));
    }

    [Fact]
    public async Task TheListPagesNewestFirstWithRolesAndBans()
    {
        using (var ban = await SendAsync(HttpMethod.Put, $"/api/v1/moderation/accounts/{_member}/bans/messages",
                   _moderator, """{"reason":"spam"}"""))
        {
            Assert.Equal(HttpStatusCode.OK, ban.StatusCode);
        }

        using var first = await SendAsync(HttpMethod.Get, $"{_accounts}?limit=2", _moderator);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var page = await first.Content.ReadFromJsonAsync<JsonElement>(Ct);
        var items = page.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal([_admin, _moderator], items.Select(IdOf));
        Assert.Equal(["admin"], items[0].GetProperty("roles").EnumerateArray().Select(r => r.GetString()));
        var cursor = page.GetProperty("nextCursor").GetString();
        Assert.NotNull(cursor);

        using var second = await SendAsync(HttpMethod.Get, $"{_accounts}?limit=2&cursor={cursor}", _moderator);
        var rest = await second.Content.ReadFromJsonAsync<JsonElement>(Ct);
        var last = Assert.Single(rest.GetProperty("items").EnumerateArray());
        Assert.Equal(_member, IdOf(last));
        Assert.Equal(["messages"], last.GetProperty("bans").EnumerateArray().Select(b => b.GetString()));
        Assert.Equal(JsonValueKind.Null, rest.GetProperty("nextCursor").ValueKind);

        // A cursor of the list does not continue a search.
        using var mixed = await SendAsync(HttpMethod.Get, $"{_accounts}?q=a&limit=2&cursor={cursor}", _moderator);
        Assert.Equal(HttpStatusCode.BadRequest, mixed.StatusCode);
    }

    [Fact]
    public async Task OnlyThoseWhoMaySeePersonalDataSearchByEmail()
    {
        using (var refused = await SendAsync(HttpMethod.Get, $"{_accounts}?q=card-member%40example.com", _moderator))
        {
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            Assert.Equal(AdminAccountEndpoints.EmailSearchForbiddenCode, await CodeOf(refused));
        }

        var found = await ItemsAsync($"{_accounts}?q=CARD-member%40example.com", _admin);
        Assert.Equal([_member], found.Select(IdOf));
        Assert.DoesNotContain("example.com", found[0].GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task TheCardShowsTheProfileRolesBansAndHistoriesButNoPersonalData()
    {
        using (var ban = await SendAsync(HttpMethod.Put, $"/api/v1/moderation/accounts/{_member}/bans/general",
                   _moderator, """{"reason":"abuse","note":"Травля"}"""))
        {
            Assert.Equal(HttpStatusCode.OK, ban.StatusCode);
        }

        using (var grant = await SendAsync(HttpMethod.Put, $"/api/v1/admin/roles/editor/accounts/{_member}", _admin))
        {
            Assert.Equal(HttpStatusCode.NoContent, grant.StatusCode);
        }

        using var response = await SendAsync(HttpMethod.Get, $"{_accounts}/{_member}", _moderator);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var card = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("alice", card.GetProperty("profile").GetProperty("nickname").GetString());
        Assert.Equal(["editor"], card.GetProperty("roles").EnumerateArray().Select(r => r.GetString()));
        var holding = Assert.Single(card.GetProperty("bans").EnumerateArray());
        Assert.Equal(("general", "abuse"), (holding.GetProperty("kind").GetString(), holding.GetProperty("reason").GetString()));
        var sanction = Assert.Single(card.GetProperty("sanctions").EnumerateArray());
        Assert.Equal(("applied", "ban_general", "Травля"), (
            sanction.GetProperty("action").GetString(),
            sanction.GetProperty("kind").GetString(),
            sanction.GetProperty("note").GetString()));
        var role = Assert.Single(card.GetProperty("roleHistory").EnumerateArray());
        Assert.Equal(("editor", "granted", _admin), (
            role.GetProperty("role").GetString(),
            role.GetProperty("action").GetString(),
            role.GetProperty("actorAccountId").GetGuid()));
        Assert.DoesNotContain("example.com", card.GetRawText(), StringComparison.OrdinalIgnoreCase);

        using var missing = await SendAsync(HttpMethod.Get, $"{_accounts}/{Guid.NewGuid()}", _moderator);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(AdminAccountEndpoints.AccountNotFoundCode, await CodeOf(missing));
    }

    [Fact]
    public async Task AUserGetsNoListAndAModeratorGrantsNoRole()
    {
        using (var list = await SendAsync(HttpMethod.Get, _accounts, _member))
        {
            Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);
        }

        using (var card = await SendAsync(HttpMethod.Get, $"{_accounts}/{_moderator}", _member))
        {
            Assert.Equal(HttpStatusCode.Forbidden, card.StatusCode);
        }

        using (var anonymous = await SendAsync(HttpMethod.Get, _accounts, null))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        }

        // The panel shows a moderator no role controls; forced, the API refuses them.
        using (var grant = await SendAsync(HttpMethod.Put, $"/api/v1/admin/roles/moderator/accounts/{_member}", _moderator))
        {
            Assert.Equal(HttpStatusCode.Forbidden, grant.StatusCode);
        }

        using (var revoke = await SendAsync(HttpMethod.Delete, $"/api/v1/admin/roles/admin/accounts/{_admin}", _moderator))
        {
            Assert.Equal(HttpStatusCode.Forbidden, revoke.StatusCode);
        }

        await using var scope = api.Services.CreateAsyncScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<AccountRoles>().OfAsync(_member, Ct));
    }

    [Fact]
    public async Task AnAdminSeesPersonalDataOnlyWithAReasonAndEveryViewIsJournaled()
    {
        await api.SaveAsync<IdentityDbContext>(AccountSession.Start(
            _member, "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/131.0 Safari/537.36",
            api.Time.GetUtcNow()));
        var browser = new DefaultHttpContext();
        browser.Connection.RemoteIpAddress = System.Net.IPAddress.Parse("203.0.113.7");
        browser.Request.Headers.UserAgent = "Mozilla/5.0 (X11; Linux x86_64; rv:133.0) Gecko/20100101 Firefox/133.0";
        await api.SaveAsync<IdentityDbContext>(SignInLogEntry.Of(
            browser, _member, SignInEvent.Password, succeeded: false, provider: null, api.Time.GetUtcNow()));
        var path = $"{_accounts}/{_member}/private";

        using (var noReason = await SendAsync(HttpMethod.Post, path, _admin, """{"reason":"  "}"""))
        {
            Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);
        }

        using (var moderator = await SendAsync(HttpMethod.Post, path, _moderator, """{"reason":"Проверка жалобы"}"""))
        {
            Assert.Equal(HttpStatusCode.Forbidden, moderator.StatusCode);
        }

        Assert.Empty(await ViewsAsync());

        using (var view = await SendAsync(HttpMethod.Post, path, _admin, """{"reason":"Запрос правообладателя №12"}"""))
        {
            Assert.Equal(HttpStatusCode.OK, view.StatusCode);
            var data = await view.Content.ReadFromJsonAsync<JsonElement>(Ct);
            Assert.Equal("Card-Member@example.com", data.GetProperty("email").GetString());
            Assert.False(data.GetProperty("hasPassword").GetBoolean());
            Assert.Equal(["email"], data.GetProperty("signInMethods").EnumerateArray()
                .Select(m => m.GetProperty("method").GetString()));
            Assert.Single(data.GetProperty("devices").EnumerateArray());
            var signIn = Assert.Single(data.GetProperty("signIns").EnumerateArray());
            Assert.Equal(("password", false, "203.0.113.7", "Firefox, Linux"), (
                signIn.GetProperty("event").GetString(), signIn.GetProperty("succeeded").GetBoolean(),
                signIn.GetProperty("network").GetString(), signIn.GetProperty("device").GetString()));
        }

        using (var missing = await SendAsync(HttpMethod.Post, $"{_accounts}/{Guid.NewGuid()}/private", _admin,
                   """{"reason":"Запрос правообладателя"}"""))
        {
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }

        var line = Assert.Single(await ViewsAsync());
        Assert.Equal((_admin, _member, "Запрос правообладателя №12"), (line.ActorAccountId, line.AccountId, line.Reason));

        using (var journal = await SendAsync(HttpMethod.Get, $"{_accounts}/private-views?accountId={_member}", _admin))
        {
            Assert.Equal(HttpStatusCode.OK, journal.StatusCode);
            var entry = Assert.Single((await journal.Content.ReadFromJsonAsync<JsonElement>(Ct)).EnumerateArray());
            Assert.Equal(_admin, entry.GetProperty("actorAccountId").GetGuid());
            Assert.DoesNotContain("example.com", entry.GetRawText(), StringComparison.OrdinalIgnoreCase);
        }

        using (var moderatorJournal = await SendAsync(HttpMethod.Get, $"{_accounts}/private-views", _moderator))
        {
            Assert.Equal(HttpStatusCode.Forbidden, moderatorJournal.StatusCode);
        }

        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var error = await Assert.ThrowsAsync<PostgresException>(() =>
            db.Database.ExecuteSqlRawAsync("UPDATE identity.personal_data_views SET reason = 'другое'", Ct));
        Assert.Contains("never updated", error.MessageText, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("someone@example.com", true)]
    [InlineData("@alice", false)]
    [InlineData("alice", false)]
    public void AnEmailIsSomethingBeforeAnAt(string query, bool email) =>
        Assert.Equal(email, AdminAccountEndpoints.IsEmail(query));

    [Theory]
    [InlineData(null, null)]
    [InlineData("    ", null)]
    [InlineData("abcd", null)]
    [InlineData("  Жалоба №5  ", "Жалоба №5")]
    public void AReasonIsFiveToFiveHundredCharacters(string? reason, string? valid)
    {
        Assert.Equal(valid, PersonalData.ValidReason(reason));
        Assert.Null(PersonalData.ValidReason(new string('а', PersonalDataView.ReasonMaxLength + 1)));
    }

    private static Guid IdOf(JsonElement item) => item.GetProperty("id").GetGuid();

    private async Task<List<PersonalDataView>> ViewsAsync()
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().PersonalDataViews.AsNoTracking()
            .ToListAsync(Ct);
    }

    private async Task<List<JsonElement>> ItemsAsync(string path, Guid account)
    {
        using var response = await SendAsync(HttpMethod.Get, path, account);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return [.. (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("items").EnumerateArray()];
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

    private async Task<Guid> SaveAccountAsync(int number, string email, string nickname, string name)
    {
        var at = api.Time.GetUtcNow().AddSeconds(number);
        var account = new Account { Id = Guid.CreateVersion7(at), CreatedAt = at };
        account.ConfirmEmail(email, email.ToLowerInvariant(), at);
        await api.SaveAsync<IdentityDbContext>(account);
        var blog = Subsite.CreatePersonal(account.Id, at);
        blog.SetNickname(nickname);
        blog.Rename(name);
        await api.SaveAsync<BlogsDbContext>(blog);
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
