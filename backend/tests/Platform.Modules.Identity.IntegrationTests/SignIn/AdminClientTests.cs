using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Identity.Access;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Identity.SignIn;
using static Platform.Modules.Identity.IntegrationTests.SignIn.OidcFlow;

namespace Platform.Modules.Identity.IntegrationTests.SignIn;

/// <summary>
/// The admin panel as a client of the provider (#160, ADR-0170) on a real database: only moderators and above get its
/// codes, its session is shorter than the site's (short tokens, a sign-in no older than 12 hours) and ends with the
/// account's role, while the site's client keeps its own rules.
/// </summary>
public sealed class AdminClientTests(IdentityApi api) : IClassFixture<IdentityApi>, IAsyncLifetime
{
    private HttpClient _browser = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetWithClientsAsync();
        _browser = api.CreateBrowser();
    }

    public ValueTask DisposeAsync()
    {
        _browser.Dispose();
        return ValueTask.CompletedTask;
    }

    [Theory]
    [InlineData(Roles.Moderator)]
    [InlineData(Roles.Editor)]
    [InlineData(Roles.Admin)]
    public async Task ModeratorAndAboveGetShortLivedAdminTokens(string role)
    {
        var account = await SignedInAsync(role);

        var tokens = await AdminTokensAsync();

        Assert.Equal((int)OidcClients.AdminAccessTokenLifetime.TotalSeconds, tokens.GetProperty("expires_in").GetInt32());
        Assert.Equal(account.Id.ToString("D"), Decode(tokens.GetProperty("access_token").GetString()!).Payload.GetProperty("sub").GetString());
        Assert.True(tokens.TryGetProperty("refresh_token", out _));
    }

    [Fact]
    public async Task OrdinaryUserGetsNoAdminCodeButStillSignsInToTheSite()
    {
        await SignedInAsync(role: null);

        var admin = await AuthorizeAsync(_browser, AuthorizeUrl(Pkce.Create(), OidcClients.AdminClientId, IdentityApi.AdminRedirect));
        var web = await AuthorizeAsync(_browser, AuthorizeUrl(Pkce.Create()));

        Assert.Equal("access_denied", admin["error"]);
        Assert.False(admin.ContainsKey("code"));
        Assert.True(web.ContainsKey("code"));
    }

    [Fact]
    public async Task AdminRefreshTokenEndsAfterAnHourUnusedWhileTheSitesLives()
    {
        await SignedInAsync(Roles.Moderator);
        var admin = await AdminTokensAsync();
        var pkce = Pkce.Create();
        var (_, web) = await ExchangeAsync(_browser, await CodeAsync(_browser, pkce), pkce.Verifier);
        api.Time.Advance(OidcClients.AdminRefreshTokenLifetime + TimeSpan.FromMinutes(1));

        var (adminStatus, adminBody) = await RefreshAsync(_browser, admin.GetProperty("refresh_token").GetString()!, OidcClients.AdminClientId);
        var (webStatus, _) = await RefreshAsync(_browser, web.GetProperty("refresh_token").GetString()!);

        Assert.Equal(HttpStatusCode.BadRequest, adminStatus);
        Assert.Equal("invalid_grant", adminBody.GetProperty("error").GetString());
        Assert.Equal(HttpStatusCode.OK, webStatus);
    }

    [Fact]
    public async Task AdminRefreshWithinTheHourRotatesTheToken()
    {
        await SignedInAsync(Roles.Moderator);
        var admin = await AdminTokensAsync();
        api.Time.Advance(TimeSpan.FromMinutes(50));

        var (status, body) = await RefreshAsync(_browser, admin.GetProperty("refresh_token").GetString()!, OidcClients.AdminClientId);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.NotEqual(admin.GetProperty("refresh_token").GetString(), body.GetProperty("refresh_token").GetString());
    }

    [Fact]
    public async Task RevokedRoleStopsTheAdminRefresh()
    {
        var account = await SignedInAsync(Roles.Moderator);
        var admin = await AdminTokensAsync();
        await using (var scope = api.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<AccountRoles>().RevokeAsync(account.Id, Roles.Moderator, RoleChange.ByCommand, Ct);
        }

        var (status, body) = await RefreshAsync(_browser, admin.GetProperty("refresh_token").GetString()!, OidcClients.AdminClientId);

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("invalid_grant", body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task SignInOlderThanTwelveHoursIsRepeatedForTheAdminPanelOnly()
    {
        await SignedInAsync(Roles.Moderator);
        api.Time.Advance(OidcClients.AdminSignInMaxAge + TimeSpan.FromMinutes(1));

        using var admin = await _browser.GetAsync(AuthorizeUrl(Pkce.Create(), OidcClients.AdminClientId, IdentityApi.AdminRedirect), Ct);
        var silent = await AuthorizeAsync(_browser, AuthorizeUrl(Pkce.Create(), OidcClients.AdminClientId, IdentityApi.AdminRedirect, prompt: "none"));
        var web = await AuthorizeAsync(_browser, AuthorizeUrl(Pkce.Create()));

        Assert.Equal(HttpStatusCode.Redirect, admin.StatusCode);
        Assert.StartsWith(IdentitySettings.DefaultSignInPath, admin.Headers.Location!.IsAbsoluteUri
            ? admin.Headers.Location.AbsolutePath
            : admin.Headers.Location.OriginalString, StringComparison.Ordinal);
        Assert.Equal("login_required", silent["error"]);
        Assert.True(web.ContainsKey("code"));
    }

    [Fact]
    public async Task MaxAgeOfTheRequestIsHonouredForAnyClient()
    {
        await SignedInAsync(role: null);
        api.Time.Advance(TimeSpan.FromMinutes(2));

        var result = await AuthorizeAsync(_browser, AuthorizeUrl(Pkce.Create(), prompt: "none") + "&max_age=60");

        Assert.Equal("login_required", result["error"]);
    }

    private async Task<Account> SignedInAsync(string? role)
    {
        var account = await api.CreateAccountAsync();
        if (role is not null)
        {
            await using var scope = api.Services.CreateAsyncScope();
            Assert.Equal(
                RoleChangeOutcome.Changed,
                await scope.ServiceProvider.GetRequiredService<AccountRoles>().GrantAsync(account.Id, role, RoleChange.ByCommand, Ct));
        }

        await SignInAtProviderAsync(_browser, account.Id);
        return account;
    }

    private async Task<JsonElement> AdminTokensAsync()
    {
        var pkce = Pkce.Create();
        var code = await CodeAsync(_browser, pkce, OidcClients.AdminClientId);
        var (status, tokens) = await ExchangeAsync(_browser, code, pkce.Verifier, OidcClients.AdminClientId, IdentityApi.AdminRedirect);
        Assert.Equal(HttpStatusCode.OK, status);
        return tokens;
    }
}
