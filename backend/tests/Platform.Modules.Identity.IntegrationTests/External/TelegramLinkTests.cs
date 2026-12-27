using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Identity.External;
using Platform.Modules.Identity.IntegrationTests.SignIn;
using Platform.Testing.Containers;

namespace Platform.Modules.Identity.IntegrationTests.External;

/// <summary>The Identity API with the real Telegram Login: its answer is signed data, so a test signs its own.</summary>
public sealed class TelegramLoginApi : IdentityApi
{
    public const string BotToken = "123456:AAtestAAtestAAtestAAtestAAtestAAtes";

    public TelegramLoginApi(PostgresFixture postgres, RedisFixture redis)
        : base(postgres, redis) => WithSetting(ExternalSignInSettings.TelegramBotTokenKey, BotToken);
}

/// <summary>
/// Telegram returns no state (ADR-0115), so its answer is taken only from the site's page that receives it.
/// </summary>
public sealed class TelegramLinkTests(TelegramLoginApi api) : IClassFixture<TelegramLoginApi>, IAsyncLifetime
{
    private const string _start = "/api/v1/sign-in/external/telegram";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await api.ResetWithClientsAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Theory]
    [InlineData("same-origin", "/settings/sign-in", 1)]
    [InlineData("same-site", "/settings/sign-in", 1)]
    [InlineData("cross-site", "/settings/sign-in?externalError=expired", 0)]
    [InlineData("none", "/settings/sign-in?externalError=expired", 0)]
    public async Task AnswerIsTakenOnlyFromAPageOfTheSite(string startedBy, string landing, int links)
    {
        var account = await api.CreateAccountAsync();
        using var browser = api.CreateBrowser();
        await OidcFlow.SignInAtProviderAsync(browser, account.Id);
        var start = await OpenAsync(browser, _start + "?link=true&returnUrl=/settings/sign-in", "same-origin");
        Assert.Equal("oauth.telegram.org", start.Host);

        var data = new Dictionary<string, string>
        {
            ["id"] = "100500",
            ["auth_date"] = api.Time.GetUtcNow().ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
        data["hash"] = Convert.ToHexStringLower(TelegramLoginProvider.Sign(data, TelegramLoginApi.BotToken));
        var done = await OpenAsync(
            browser, _start + "/callback?" + string.Join('&', data.Select(p => p.Key + "=" + p.Value)), startedBy);

        Assert.Equal(landing, done.PathAndQuery);
        await using var scope = api.Services.CreateAsyncScope();
        Assert.Equal(links, (await scope.ServiceProvider.GetRequiredService<ExternalIdentities>().ListAsync(account.Id, Ct)).Length);
    }

    private static async Task<Uri> OpenAsync(HttpClient browser, string address, string startedBy)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.Add("Sec-Fetch-Site", startedBy);
        using var response = await browser.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return response.Headers.Location!;
    }
}

/// <summary>Who started a navigation (<see cref="SitePages"/>).</summary>
public sealed class SitePagesTests
{
    [Theory]
    [InlineData("same-origin", null, true)]
    [InlineData("same-site", null, true)]
    [InlineData("cross-site", "https://site.example/settings", false)]
    [InlineData("none", null, false)]
    [InlineData(null, "https://site.example/settings/account", true)]
    [InlineData(null, "https://SITE.example/", true)]
    [InlineData(null, "https://site.example.evil.example/", false)]
    [InlineData(null, "http://site.example/", false)]
    [InlineData(null, "not an address", false)]
    [InlineData(null, null, false)]
    public void BrowserSaysItFirstAndTheRefererAfter(string? fetchSite, string? referer, bool expected)
    {
        var request = new DefaultHttpContext().Request;
        if (fetchSite is not null)
        {
            request.Headers["Sec-Fetch-Site"] = fetchSite;
        }

        if (referer is not null)
        {
            request.Headers.Referer = referer;
        }

        Assert.Equal(expected, SitePages.Started(request, ["https://site.example/"]));
    }
}
