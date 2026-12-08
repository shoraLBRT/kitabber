using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Platform.Realtime;
using Platform.Testing.Api;
using Platform.Testing.Realtime;

namespace Platform.Modules.Blogs.IntegrationTests;

/// <summary>
/// E04-09 (#213, FR-PROFILE, ADR-0231): «Показывать, когда я онлайн» and who sees the status over the realtime channel.
/// Whoever hid theirs sees nobody's, and a choice, a block or a freeze made while a page is open works for that page.
/// Instances, tabs and the grace period are in PresenceIntegrationTests.
/// </summary>
public sealed class PresenceApiTests(ProfilesApi api) : IClassFixture<ProfilesApi>, IAsyncLifetime
{
    private const string _settings = "/api/v1/profiles/me/presence";

    private readonly Guid _anna = Guid.CreateVersion7();
    private readonly Guid _boris = Guid.CreateVersion7();
    private readonly List<HubClient> _clients = [];
    private HttpClient _client = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        _client = api.CreateClient();
        await api.SaveAsync<BlogsDbContext>(
            Subsite.CreatePersonal(_anna, api.Time.GetUtcNow()), Subsite.CreatePersonal(_boris, api.Time.GetUtcNow()));
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var client in _clients)
        {
            await client.DisposeAsync();
        }

        _client.Dispose();
    }

    [Fact]
    public async Task TheStatusIsShownUntilItsOwnerTurnsItOff()
    {
        Assert.True(await ShowOnlineOf(await SendAsync(HttpMethod.Get, _settings, _anna)));
        Assert.False(await ShowOnlineOf(await ShowAsync(_anna, false)));
        Assert.False(await ShowOnlineOf(await SendAsync(HttpMethod.Get, _settings, _anna)));
        Assert.True(await ShowOnlineOf(await ShowAsync(_anna, true)));
        Assert.True(await ShowOnlineOf(await SendAsync(HttpMethod.Get, _settings, _boris)));
    }

    [Fact]
    public async Task AGuestHasNoSuchSettingAndABrokenChoiceIsRefused()
    {
        using var read = await SendAsync(HttpMethod.Get, _settings, null);
        using var write = await SendAsync(HttpMethod.Put, _settings, null, new { showOnline = false });
        using var broken = await SendAsync(HttpMethod.Put, _settings, _anna, new { showOnline = "maybe" });

        Assert.Equal(HttpStatusCode.Unauthorized, read.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, write.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, broken.StatusCode);
    }

    [Fact]
    public async Task WhoeverHidesTheStatusGoesOfflineOnThePagesAlreadyOpenAndComesBack()
    {
        await ConnectAsync(_anna);
        var boris = await WatchAsync(_boris, _anna);
        Assert.True(await boris.NextPresenceAsync(_anna, Ct));

        (await ShowAsync(_anna, false)).Dispose();
        Assert.False(await LookAgainAsync(boris, _anna));

        // A page opened after that learns no more than one open before.
        var later = await WatchAsync(_boris, _anna);
        Assert.False(await later.NextPresenceAsync(_anna, Ct));

        (await ShowAsync(_anna, true)).Dispose();
        Assert.True(await LookAgainAsync(boris, _anna));
    }

    [Fact]
    public async Task WhoeverHidTheirStatusDoesNotSeeOthers()
    {
        await ConnectAsync(_anna);
        var boris = await WatchAsync(_boris, _anna);
        Assert.True(await boris.NextPresenceAsync(_anna, Ct));

        (await ShowAsync(_boris, false)).Dispose();
        Assert.False(await LookAgainAsync(boris, _anna));

        var later = await WatchAsync(_boris, _anna);
        Assert.False(await later.NextPresenceAsync(_anna, Ct));
        // Nor their own, as nobody sees it.
        await later.SubscribeAsync(RealtimeTopic.Presence(_boris), Ct);
        Assert.False(await later.NextPresenceAsync(_boris, Ct));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ABlockHidesTheStatusFromBothSides(bool byTheOwner)
    {
        await ConnectAsync(_anna);
        var boris = await WatchAsync(_boris, _anna);
        Assert.True(await boris.NextPresenceAsync(_anna, Ct));

        var (who, whom) = byTheOwner ? (_anna, _boris) : (_boris, _anna);
        using var blocked = await SendAsync(HttpMethod.Put, $"/api/v1/preferences/me/blocks/{whom}", who);
        Assert.True(blocked.IsSuccessStatusCode, blocked.StatusCode.ToString());

        Assert.False(await LookAgainAsync(boris, _anna));
    }

    [Fact]
    public async Task FrozenAndErasedAccountsAreNeverOnlineAndSeeNobody()
    {
        var now = api.Time.GetUtcNow();
        Guid frozen = Guid.CreateVersion7(), erased = Guid.CreateVersion7(), withoutBlog = Guid.CreateVersion7();
        var frozenBlog = Subsite.CreatePersonal(frozen, now);
        frozenBlog.Freeze(now);
        var erasedBlog = Subsite.CreatePersonal(erased, now);
        erasedBlog.Erase(now);
        await api.SaveAsync<BlogsDbContext>(frozenBlog, erasedBlog);
        PresencePair[] refused =
            [new(_boris, frozen), new(_boris, erased), new(frozen, _anna), new(erased, _anna), new(_boris, withoutBlog)];
        // The own status, and a reader whose personal blog is not made yet.
        PresencePair[] allowed = [new(_boris, _anna), new(_anna, _anna), new(withoutBlog, _anna)];

        await using var scope = api.Services.CreateAsyncScope();
        var visible = await scope.ServiceProvider.GetRequiredService<IPresenceRules>()
            .VisibleAsync([.. refused, .. allowed], Ct);

        Assert.Equivalent(allowed, visible, strict: true);
    }

    [Fact]
    public async Task ThePublicProfileDoesNotCarryTheStatus()
    {
        await ConnectAsync(_anna);

        using var profile = await SendAsync(HttpMethod.Get, $"/api/v1/profiles/by-account/{_anna}", _boris);

        var fields = (await profile.Content.ReadFromJsonAsync<JsonElement>(Ct)).EnumerateObject().Select(p => p.Name);
        Assert.DoesNotContain(fields, name => name.Contains("online", StringComparison.OrdinalIgnoreCase));
    }

    private async Task<HubClient> ConnectAsync(Guid account)
    {
        var client = await HubClient.ConnectAsync(api, account, Ct);
        _clients.Add(client);
        return client;
    }

    private async Task<HubClient> WatchAsync(Guid viewer, Guid account)
    {
        var client = await ConnectAsync(viewer);
        await client.SubscribeAsync(RealtimeTopic.Presence(account), Ct);
        return client;
    }

    // What the service does every ten seconds.
    private async Task<bool> LookAgainAsync(HubClient watcher, Guid account)
    {
        await api.Services.GetRequiredService<PresenceMonitor>().RefreshAsync(Ct);
        return await watcher.NextPresenceAsync(account, Ct);
    }

    private Task<HttpResponseMessage> ShowAsync(Guid account, bool showOnline) =>
        SendAsync(HttpMethod.Put, _settings, account, new { showOnline });

    private static async Task<bool> ShowOnlineOf(HttpResponseMessage response)
    {
        using (response)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("showOnline").GetBoolean();
        }
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, Guid? account, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (account is { } id)
        {
            request.As(id.ToString("D"));
        }

        return await _client.SendAsync(request, Ct);
    }
}
