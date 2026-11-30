using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Platform.Http;
using Platform.Modules.Identity.Access;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Identity.IntegrationTests.SignIn;
using Platform.Testing.Containers;

namespace Platform.Modules.Identity.IntegrationTests.Access;

/// <summary>The Identity host with one test endpoint per right of the matrix, each behind that right's policy.</summary>
public sealed class RoleApi : IdentityApi
{
    public RoleApi(PostgresFixture postgres, RedisFixture redis)
        : base(postgres, redis) =>
        WithModule(services => services.AddApiEndpoints<PermissionTestEndpoints>());
}

/// <summary><c>GET /api/v1/test/permissions/{name}</c>: 204 when the request has the right.</summary>
public sealed class PermissionTestEndpoints : IApiEndpoints
{
    public const string Path = "/api/v1/test/permissions/";

    public void MapV1(IEndpointRouteBuilder v1)
    {
        foreach (var permission in Permissions.All)
        {
            v1.MapGet("/test/permissions/" + permission.Name, () => Results.NoContent())
                .RequireAuthorization(Permissions.Policy(permission.Name));
        }
    }
}

/// <summary>
/// E15-01 (ADR-0168) on a real database: every right's policy for every role, a revoked role refused on the next
/// request of the same token, grants and revokes by the command and the admin API written to the journal, the last
/// admin kept, the journal not rewritable, and the roles gone with a deleted account while its journal stays.
/// </summary>
public sealed class RoleApiTests(RoleApi api) : IClassFixture<RoleApi>, IAsyncLifetime
{
    private const string _admin = "/api/v1/admin/roles";

    private readonly List<HttpClient> _clients = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string> SignedInRoles => [Roles.User, Roles.Moderator, Roles.Editor, Roles.Admin];

    public async ValueTask InitializeAsync() => await api.ResetWithClientsAsync();

    public ValueTask DisposeAsync()
    {
        _clients.ForEach(c => c.Dispose());
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task GuestHasOnlyTheGuestsRights()
    {
        foreach (var permission in Permissions.All)
        {
            using var response = await SendAsync(HttpMethod.Get, PermissionTestEndpoints.Path + permission.Name, null);
            Assert.Equal(
                permission.MinimumRole == Roles.Guest ? HttpStatusCode.NoContent : HttpStatusCode.Unauthorized,
                response.StatusCode);
        }
    }

    [Theory]
    [MemberData(nameof(SignedInRoles))]
    public async Task EachRoleIsAllowedExactlyItsRightsOfTheMatrix(string role)
    {
        var (account, token) = await SignInAsync();
        if (role != Roles.User)
        {
            Assert.Equal(RoleChangeOutcome.Changed, await GrantAsync(account, role));
        }

        var rank = Roles.RankOf(role);
        foreach (var permission in Permissions.All)
        {
            using var response = await SendAsync(HttpMethod.Get, PermissionTestEndpoints.Path + permission.Name, token);
            Assert.True(
                (Permissions.AllowsEverywhere(rank, permission) ? HttpStatusCode.NoContent : HttpStatusCode.Forbidden)
                == response.StatusCode,
                $"{role} {permission.Name}: {response.StatusCode}");
        }

        using var access = await SendAsync(HttpMethod.Get, "/api/v1/account/roles", token);
        var body = await access.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(role == Roles.User ? [] : [role], Strings(body.GetProperty("roles")));
        Assert.Equal(
            Permissions.All.Where(p => Permissions.AllowsEverywhere(rank, p)).Select(p => p.Name),
            Strings(body.GetProperty("permissions")));
    }

    [Fact]
    public async Task RevokedRoleIsRefusedOnTheNextRequestOfTheSameToken()
    {
        var (account, token) = await SignInAsync();
        await GrantAsync(account, Roles.Moderator);
        var path = PermissionTestEndpoints.Path + Permissions.ReportsHandle;
        using (var allowed = await SendAsync(HttpMethod.Get, path, token))
        {
            Assert.Equal(HttpStatusCode.NoContent, allowed.StatusCode);
        }

        await using (var scope = api.Services.CreateAsyncScope())
        {
            Assert.Equal(RoleChangeOutcome.Changed, await scope.ServiceProvider.GetRequiredService<AccountRoles>()
                .RevokeAsync(account, Roles.Moderator, RoleChange.ByCommand, Ct));
        }

        using var refused = await SendAsync(HttpMethod.Get, path, token);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
    }

    [Fact]
    public async Task CommandGrantsTheFirstAdminByEmailAndWritesTheJournal()
    {
        var account = await CreateConfirmedAccountAsync("first.admin@example.com");
        using var output = new StringWriter();

        await using (var scope = api.Services.CreateAsyncScope())
        {
            var roles = scope.ServiceProvider.GetRequiredService<AccountRoles>();
            Assert.Equal(0, await RoleCommand.RunAsync(roles, ["grant", "First.Admin@Example.com", "admin"], output, TextWriter.Null, Ct));
            Assert.Equal(0, await RoleCommand.RunAsync(roles, ["grant", account.ToString(), "admin"], output, TextWriter.Null, Ct));
            Assert.Equal(0, await RoleCommand.RunAsync(roles, [], output, TextWriter.Null, Ct));
            using var error = new StringWriter();
            Assert.Equal(2, await RoleCommand.RunAsync(roles, ["revoke", account.ToString(), "admin"], output, error, Ct));
            Assert.Contains("last admin", error.ToString(), StringComparison.Ordinal);
            Assert.Equal(2, await RoleCommand.RunAsync(roles, ["grant", "nobody@example.com", "admin"], output, error, Ct));
            Assert.Contains("No account 'nobody@example.com'", error.ToString(), StringComparison.Ordinal);
        }

        var lines = output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal($"{account:D} granted admin", lines[0]);
        Assert.Equal($"{account:D} already has admin", lines[1]);
        Assert.StartsWith($"{account:D} admin ", lines[2], StringComparison.Ordinal);
        var journal = await JournalAsync();
        var entry = Assert.Single(journal);
        Assert.Equal((account, Roles.Admin, RoleAuditAction.Granted, RoleAuditSource.Command, (Guid?)null),
            (entry.AccountId, entry.Role, entry.Action, entry.Source, entry.ActorAccountId));
    }

    [Fact]
    public async Task AdminGrantsAndRevokesThroughTheApiAndEachChangeIsJournaled()
    {
        var (admin, token) = await SignInAsync();
        await GrantAsync(admin, Roles.Admin);
        var target = await CreateConfirmedAccountAsync($"{Guid.NewGuid():N}@example.com");

        using (var granted = await SendAsync(HttpMethod.Put, $"{_admin}/editor/accounts/{target}", token))
        using (var again = await SendAsync(HttpMethod.Put, $"{_admin}/editor/accounts/{target}", token))
        using (var holders = await SendAsync(HttpMethod.Get, _admin, token))
        {
            Assert.Equal(HttpStatusCode.NoContent, granted.StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
            var list = await holders.Content.ReadFromJsonAsync<JsonElement>(Ct);
            Assert.Equal(
                [(admin.ToString(), "admin"), (target.ToString(), "editor")],
                list.EnumerateArray().Select(h => (h.GetProperty("accountId").GetString()!, h.GetProperty("role").GetString()!)));
        }

        using (var revoked = await SendAsync(HttpMethod.Delete, $"{_admin}/editor/accounts/{target}", token))
        using (var unknown = await SendAsync(HttpMethod.Put, $"{_admin}/topic_moderator/accounts/{target}", token))
        using (var missing = await SendAsync(HttpMethod.Put, $"{_admin}/editor/accounts/{Guid.CreateVersion7()}", token))
        using (var last = await SendAsync(HttpMethod.Delete, $"{_admin}/admin/accounts/{admin}", token))
        {
            Assert.Equal(HttpStatusCode.NoContent, revoked.StatusCode);
            Assert.Equal((HttpStatusCode.BadRequest, "unknown_role"), (unknown.StatusCode, await CodeAsync(unknown)));
            Assert.Equal((HttpStatusCode.NotFound, "account_not_found"), (missing.StatusCode, await CodeAsync(missing)));
            Assert.Equal((HttpStatusCode.Conflict, "last_admin"), (last.StatusCode, await CodeAsync(last)));
        }

        using var audit = await SendAsync(HttpMethod.Get, $"{_admin}/audit?accountId={target}", token);
        var lines = (await audit.Content.ReadFromJsonAsync<JsonElement>(Ct)).EnumerateArray().ToList();
        Assert.Equal(["revoked", "granted"], lines.Select(l => l.GetProperty("action").GetString()));
        Assert.All(lines, l =>
        {
            Assert.Equal("editor", l.GetProperty("role").GetString());
            Assert.Equal("api", l.GetProperty("source").GetString());
            Assert.Equal(admin.ToString(), l.GetProperty("actorAccountId").GetString());
        });
    }

    [Fact]
    public async Task AdminApiRefusesGuestsAndEveryoneButAdmins()
    {
        var target = await CreateConfirmedAccountAsync($"{Guid.NewGuid():N}@example.com");
        var (editor, token) = await SignInAsync();
        await GrantAsync(editor, Roles.Editor);

        foreach (var (method, path) in new[]
        {
            (HttpMethod.Get, _admin), (HttpMethod.Get, $"{_admin}/audit"),
            (HttpMethod.Put, $"{_admin}/admin/accounts/{target}"), (HttpMethod.Delete, $"{_admin}/editor/accounts/{editor}"),
        })
        {
            using var guest = await SendAsync(method, path, null);
            using var refused = await SendAsync(method, path, token);
            Assert.Equal(HttpStatusCode.Unauthorized, guest.StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        }

        await using var scope = api.Services.CreateAsyncScope();
        Assert.Equal([Roles.Editor], await scope.ServiceProvider.GetRequiredService<AccountRoles>().OfAsync(editor, Ct));
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<AccountRoles>().OfAsync(target, Ct));
    }

    [Fact]
    public async Task JournalLineCannotBeRewritten()
    {
        var account = await CreateConfirmedAccountAsync($"{Guid.NewGuid():N}@example.com");
        await GrantAsync(account, Roles.Moderator);

        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var error = await Assert.ThrowsAsync<PostgresException>(() =>
            db.Database.ExecuteSqlRawAsync("UPDATE identity.role_audit SET role = 'admin'", Ct));
        Assert.Contains("never updated", error.MessageText, StringComparison.Ordinal);
        Assert.Equal(Roles.Moderator, (await JournalAsync()).Single().Role);
    }

    [Fact]
    public async Task DeletedAccountLosesItsRolesAndItsJournalKeepsTheIds()
    {
        var account = await CreateConfirmedAccountAsync($"{Guid.NewGuid():N}@example.com");
        await GrantAsync(account, Roles.Moderator);

        await using (var scope = api.Services.CreateAsyncScope())
        {
            Assert.True(await scope.ServiceProvider.GetRequiredService<AccountDeletions>().DeleteAsync(account, Ct));
        }

        await using var check = api.Services.CreateAsyncScope();
        var db = check.ServiceProvider.GetRequiredService<IdentityDbContext>();
        Assert.False(await db.AccountRoles.AnyAsync(r => r.AccountId == account, Ct));
        Assert.Equal(account, (await JournalAsync()).Single().AccountId);
    }

    private async Task<(Guid Account, string Token)> SignInAsync()
    {
        var browser = api.CreateBrowser();
        _clients.Add(browser);
        var (account, tokens) = await OidcFlow.SignInAsync(api, browser);
        return (account.Id, tokens.GetProperty("access_token").GetString()!);
    }

    private async Task<Guid> CreateConfirmedAccountAsync(string email)
    {
        var account = Account.Create(api.Time);
        account.ConfirmEmail(email, Identity.Email.EmailAddresses.Normalize(email)!, api.Time.GetUtcNow());
        await api.SaveAsync<IdentityDbContext>(account);
        return account.Id;
    }

    private async Task<RoleChangeOutcome> GrantAsync(Guid account, string role)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AccountRoles>().GrantAsync(account, role, RoleChange.ByCommand, Ct);
    }

    private async Task<List<RoleAuditEntry>> JournalAsync()
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().RoleAudit.AsNoTracking()
            .OrderBy(e => e.At).ToListAsync(Ct);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? accessToken)
    {
        var client = api.CreateClient();
        _clients.Add(client);
        using var request = new HttpRequestMessage(method, path);
        if (accessToken is not null)
        {
            request.Headers.Authorization = new("Bearer", accessToken);
        }

        return await client.SendAsync(request, Ct);
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("code").GetString();

    private static string[] Strings(JsonElement array) => [.. array.EnumerateArray().Select(e => e.GetString()!)];
}
