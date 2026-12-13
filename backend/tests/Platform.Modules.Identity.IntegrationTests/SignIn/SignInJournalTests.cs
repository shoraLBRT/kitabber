using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Identity.IntegrationTests.Registration;
using Platform.Modules.Identity.SignIn;
using static Platform.Modules.Identity.IntegrationTests.Registration.RegistrationApi;

namespace Platform.Modules.Identity.IntegrationTests.SignIn;

/// <summary>
/// The sign-in journal (E17-06b, F-07, ADR-0266) on a real database: every sign-in by password or code, successful or
/// not, every password reset and change and every «Выйти со всех устройств» is a line with the time, the account when it
/// is known, the way, the result, the client's network and browser; the owner reads their newest lines, the lines go
/// with the account and are deleted after the retention period. External providers: <c>ExternalSignInTests</c>.
/// </summary>
public sealed class SignInJournalTests(RegistrationApi api) : IClassFixture<RegistrationApi>, IAsyncLifetime
{
    private const string _password = "secret-1";
    private const string _newPassword = "secret-2";
    private const string _journalPath = "/api/v1/account/sign-ins";
    private const string _chrome = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36";

    private readonly List<HttpClient> _browsers = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await api.ResetAndDeliverAsync();

    public ValueTask DisposeAsync()
    {
        _browsers.ForEach(b => b.Dispose());
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task PasswordSignInsSucceededOrNotAreJournaledAndTheOwnerReadsThem()
    {
        var (email, account) = await RegisteredAsync();
        var browser = Browser();

        (await PasswordAsync(browser, email, "wrong-password")).Dispose();
        (await PasswordAsync(browser, NewAddress("nobody"), _password)).Dispose();
        api.Time.Advance(TimeSpan.FromMinutes(1));
        using (var signedIn = await PasswordAsync(browser, email, _password))
        {
            Assert.Equal(HttpStatusCode.NoContent, signedIn.StatusCode);
        }

        var lines = await JournalAsync(await AccessTokenAsync(browser));

        Assert.Equal([("password", true), ("password", false)], lines.Select(l => (
            l.GetProperty("event").GetString(), l.GetProperty("succeeded").GetBoolean())));
        Assert.Equal(api.Time.GetUtcNow(), lines[0].GetProperty("at").GetDateTimeOffset());
        Assert.Equal("Chrome, Windows", lines[0].GetProperty("device").GetString());
        Assert.Equal(_chrome, lines[0].GetProperty("userAgent").GetString());
        Assert.False(string.IsNullOrEmpty(lines[0].GetProperty("network").GetString()));
        var stored = await StoredAsync();
        Assert.Single(stored, l => l.AccountId is null && l is { Event: SignInEvent.Password, Succeeded: false });
        Assert.Equal(2, stored.Count(l => l.AccountId == account));
        // Neither the address nor the password typed is kept.
        var raw = JsonSerializer.Serialize(stored);
        Assert.DoesNotContain(email.Split('@')[0], raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("wrong-password", raw, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CodeSignInsSucceededOrNotAreJournaled()
    {
        var (email, account) = await RegisteredAsync();
        var browser = Browser();
        var (challenge, code) = await RequestCodeAsync(browser, email);

        using (var wrong = await ConfirmCodeAsync(browser, challenge, code == "000000" ? "111111" : "000000"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        }

        using (var signedIn = await ConfirmCodeAsync(browser, challenge, code))
        {
            Assert.Equal(HttpStatusCode.NoContent, signedIn.StatusCode);
        }

        Assert.Equal(
            [(SignInEvent.Code, false), (SignInEvent.Code, true)],
            (await StoredAsync()).Where(l => l.AccountId == account).Select(l => (l.Event, l.Succeeded)));
    }

    [Fact]
    public async Task PasswordResetChangeAndSignOutEverywhereAreJournaled()
    {
        var (email, account) = await RegisteredAsync();
        var browser = Browser();
        var (resetId, code) = await RequestResetAsync(browser, email);
        (await ConfirmResetAsync(browser, resetId, code == "000000" ? "111111" : "000000", _newPassword)).Dispose();
        using (var reset = await ConfirmResetAsync(browser, resetId, code, _newPassword))
        {
            Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);
        }

        var token = await AccessTokenAsync(browser);
        (await SendAsync(HttpMethod.Put, "/api/v1/account/password", token,
            new { currentPassword = "not-it-at-all", newPassword = _password })).Dispose();
        using (var changed = await SendAsync(HttpMethod.Put, "/api/v1/account/password", token,
                   new { currentPassword = _newPassword, newPassword = _password }))
        {
            Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);
        }

        using (var others = await SendAsync(HttpMethod.Post, "/api/v1/account/sessions/sign-out-others", token))
        {
            Assert.Equal(HttpStatusCode.OK, others.StatusCode);
        }

        Assert.Equal(
            [
                ("sign_out_everywhere", true), ("password_change", true), ("password_change", false),
                ("password_reset", true), ("password_reset", false),
            ],
            (await JournalAsync(token)).Select(l => (l.GetProperty("event").GetString(), l.GetProperty("succeeded").GetBoolean())));
        Assert.All(await StoredAsync(), l => Assert.Equal(account, l.AccountId));
    }

    [Fact]
    public async Task OnlyTheOwnerReadsTheirJournal()
    {
        var (email, _) = await RegisteredAsync("owner");
        (await PasswordAsync(Browser(), email, "wrong-password")).Dispose();
        var (otherEmail, _) = await RegisteredAsync("other");
        var other = Browser();
        (await PasswordAsync(other, otherEmail, _password)).Dispose();

        using (var guest = await SendAsync(HttpMethod.Get, _journalPath, accessToken: null))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, guest.StatusCode);
        }

        var lines = await JournalAsync(await AccessTokenAsync(other));
        var line = Assert.Single(lines);
        Assert.True(line.GetProperty("succeeded").GetBoolean());
    }

    [Fact]
    public async Task LinesPastTheRetentionPeriodAreDeletedAndTheAccountTakesItsLinesAlong()
    {
        var (email, account) = await RegisteredAsync();
        (await PasswordAsync(Browser(), email, "wrong-password")).Dispose();
        (await PasswordAsync(Browser(), NewAddress("nobody"), _password)).Dispose();
        api.Time.Advance(SignInJournal.Retention - TimeSpan.FromDays(1));
        (await PasswordAsync(Browser(), email, _password)).Dispose();
        api.Time.Advance(TimeSpan.FromDays(2));

        await using (var scope = api.Services.CreateAsyncScope())
        {
            // The hourly erasure round may have taken them first, as the fake clock moved: either way they are gone.
            await scope.ServiceProvider.GetRequiredService<SignInJournal>().PurgeAsync(Ct);
        }

        var left = Assert.Single(await StoredAsync());
        Assert.Equal((account, true), (left.AccountId, left.Succeeded));

        await using (var scope = api.Services.CreateAsyncScope())
        {
            Assert.True(await scope.ServiceProvider.GetRequiredService<AccountDeletions>().DeleteAsync(account, Ct));
        }

        Assert.Empty(await StoredAsync());
    }

    [Theory]
    [InlineData("203.0.113.7", "203.0.113.7")]
    [InlineData("::ffff:203.0.113.7", "203.0.113.7")]
    [InlineData("2001:db8:1:2:3:4:5:6", "2001:db8:1:2::/64")]
    public void TheNetworkIsKeptAsTheRateLimitsCountIt(string address, string network)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse(address);
        context.Request.Headers.UserAgent = new string('x', 1000);

        var entry = SignInLogEntry.Of(context, null, SignInEvent.Password, false, null, DateTimeOffset.UnixEpoch);

        Assert.Equal(network, entry.Network);
        Assert.Equal(SignInLogEntry.UserAgentMaxLength, entry.UserAgent!.Length);
        Assert.Null(SignInLogEntry.Of(new DefaultHttpContext(), null, SignInEvent.Code, false, null, DateTimeOffset.UnixEpoch)
            .UserAgent);
    }

    private HttpClient Browser()
    {
        var browser = api.CreateBrowser();
        browser.DefaultRequestHeaders.UserAgent.ParseAdd(_chrome);
        _browsers.Add(browser);
        return browser;
    }

    private static Task<HttpResponseMessage> PasswordAsync(HttpClient client, string email, string password) =>
        client.PostAsJsonAsync("/api/v1/sign-in/password", new { email, password }, Ct);

    private async Task<(Guid ChallengeId, string Code)> RequestCodeAsync(HttpClient client, string email)
    {
        using var sent = await client.PostAsJsonAsync("/api/v1/sign-in/code", new { email }, Ct);
        Assert.Equal(HttpStatusCode.Accepted, sent.StatusCode);
        var challenge = (await sent.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("challengeId").GetGuid();
        // The registration letter is the first one to the address.
        return (challenge, await api.CodeFromMailpitAsync(email, 2));
    }

    private static Task<HttpResponseMessage> ConfirmCodeAsync(HttpClient client, Guid challengeId, string code) =>
        client.PostAsJsonAsync($"/api/v1/sign-in/code/{challengeId}/confirmation", new { code }, Ct);

    private async Task<(Guid ResetId, string Code)> RequestResetAsync(HttpClient client, string email)
    {
        using var sent = await client.PostAsJsonAsync("/api/v1/password-reset", new { email }, Ct);
        Assert.Equal(HttpStatusCode.Accepted, sent.StatusCode);
        var resetId = (await sent.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("resetId").GetGuid();
        return (resetId, await api.CodeFromMailpitAsync(email, 2));
    }

    private static Task<HttpResponseMessage> ConfirmResetAsync(HttpClient client, Guid resetId, string code, string password) =>
        client.PostAsJsonAsync($"/api/v1/password-reset/{resetId}/confirmation", new { code, password }, Ct);

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? accessToken, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (accessToken is not null)
        {
            request.Headers.Authorization = new("Bearer", accessToken);
        }

        request.Headers.UserAgent.ParseAdd(_chrome);
        var client = api.CreateClient();
        return await client.SendAsync(request, Ct);
    }

    private async Task<JsonElement[]> JournalAsync(string accessToken)
    {
        using var response = await SendAsync(HttpMethod.Get, _journalPath, accessToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return [.. (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).EnumerateArray()];
    }

    // The access token of the browser's provider session, through the site's authorization code flow.
    private static async Task<string> AccessTokenAsync(HttpClient browser)
    {
        var pkce = Pkce.Create();
        var code = await OidcFlow.CodeAsync(browser, pkce);
        var (status, tokens) = await OidcFlow.ExchangeAsync(browser, code, pkce.Verifier);
        Assert.Equal(HttpStatusCode.OK, status);
        return tokens.GetProperty("access_token").GetString()!;
    }

    private async Task<List<SignInLogEntry>> StoredAsync()
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().SignInLog.AsNoTracking()
            .OrderBy(l => l.Id).ToListAsync(Ct);
    }

    // A person who registered with the password and confirmed the address: the address and the account.
    private async Task<(string Email, Guid Account)> RegisteredAsync(string name = "reader")
    {
        using var client = api.CreateClient();
        var email = NewAddress(name);
        var (registration, code) = await api.RegisterAndReadCodeAsync(client, email);
        using var confirmed = await ConfirmAsync(client, registration, code);
        Assert.Equal(HttpStatusCode.NoContent, confirmed.StatusCode);
        return (email, registration);
    }
}
