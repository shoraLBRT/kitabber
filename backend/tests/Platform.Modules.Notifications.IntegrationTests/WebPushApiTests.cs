using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Notifications.Push;
using Platform.Testing.Api;
using Platform.Testing.Containers;

namespace Platform.Modules.Notifications.IntegrationTests;

/// <summary>The Api host with the fake push (<c>Notifications:WebPush:Provider=Fake</c>), signed in by the test scheme.</summary>
public sealed class PushApi : IntegrationApiFactory
{
    public PushApi(PostgresFixture postgres, RedisFixture redis)
        : base(postgres, redis)
    {
        WithSetting(WebPushSettings.ProviderKey, nameof(WebPushProvider.Fake));
        WithSetting(Mails.NotificationMailSettings.SiteUrlKey, "https://example.test");
        WithSetting(Mails.UnsubscribeTokens.KeyKey, NotificationMailHost.UnsubscribeKey);
        WithModule(services => services.AddTestAuthentication());
    }
}

/// <summary>
/// E12-06 (FR-NOTIFY, ADR-0200): the browser subscribes to push only through these calls, which the site makes after the
/// person pressed «Включить»: the public key; saving the subscription of the signed-in account, one row per browser,
/// moved to the account that saved it last; its removal, which leaves another's alone; refused requests and a guest.
/// </summary>
public sealed class WebPushApiTests(PushApi api) : IClassFixture<PushApi>, IAsyncLifetime
{
    private const string _key = "/api/v1/notifications/push/key";
    private const string _subscribe = "/api/v1/notifications/me/push-subscriptions";
    private const string _remove = "/api/v1/notifications/me/push-subscriptions/remove";
    private const string _endpoint = "https://push.example.test/send/browser-1";
    private readonly Guid _anna = Guid.CreateVersion7();
    private readonly Guid _boris = Guid.CreateVersion7();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await api.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task TheKeyIsGivenToAnyone()
    {
        using var client = api.CreateClient();
        using var response = await client.GetAsync(_key, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(WebPushSettings.FakePublicKey, body.GetProperty("publicKey").GetString());
    }

    [Fact]
    public async Task ABrowserIsSavedOnceAndMovesToTheAccountThatSavedItLast()
    {
        using var client = api.CreateClient();
        using var first = await SendAsync(client, _subscribe, _anna, Subscription(_endpoint, "key-1"));
        using var again = await SendAsync(client, _subscribe, _anna, Subscription(_endpoint, "key-2"));
        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
        var saved = Assert.Single(await BrowsersAsync());
        Assert.Equal((_anna, _endpoint, "key-2", "auth-1"), (saved.AccountId, saved.Endpoint, saved.P256dh, saved.Auth));

        using var boris = await SendAsync(client, _subscribe, _boris, Subscription(_endpoint, "key-3"));

        Assert.Equal(HttpStatusCode.NoContent, boris.StatusCode);
        Assert.Equal(_boris, Assert.Single(await BrowsersAsync()).AccountId);
    }

    [Fact]
    public async Task RemovalDeletesOnlyTheOwnBrowser()
    {
        using var client = api.CreateClient();
        const string other = "https://push.example.test/send/browser-2";
        (await SendAsync(client, _subscribe, _anna, Subscription(_endpoint, "key-1"))).Dispose();
        (await SendAsync(client, _subscribe, _boris, Subscription(other, "key-2"))).Dispose();

        using var foreign = await SendAsync(client, _remove, _anna, new { endpoint = other });
        using var own = await SendAsync(client, _remove, _anna, new { endpoint = _endpoint });
        using var repeated = await SendAsync(client, _remove, _anna, new { endpoint = _endpoint });

        Assert.Equal(HttpStatusCode.NoContent, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, own.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, repeated.StatusCode);
        Assert.Equal(other, Assert.Single(await BrowsersAsync()).Endpoint);
    }

    [Theory]
    [InlineData("http://push.example.test/send/1", "key", "auth", "endpoint")]
    [InlineData("not a url", "key", "auth", "endpoint")]
    // E17-06 (ADR-0263): the server posts to the address, so nothing inside the network and no odd port or user name.
    [InlineData("https://127.0.0.1/send/1", "key", "auth", "endpoint")]
    [InlineData("https://10.0.0.5/send/1", "key", "auth", "endpoint")]
    [InlineData("https://169.254.169.254/latest/meta-data", "key", "auth", "endpoint")]
    [InlineData("https://[::1]/send/1", "key", "auth", "endpoint")]
    [InlineData("https://localhost/send/1", "key", "auth", "endpoint")]
    [InlineData("https://redis/send/1", "key", "auth", "endpoint")]
    [InlineData("https://push.example.test:6379/send/1", "key", "auth", "endpoint")]
    [InlineData("https://user:secret@push.example.test/send/1", "key", "auth", "endpoint")]
    [InlineData(_endpoint, "", "auth", "keys.p256dh")]
    [InlineData(_endpoint, "key", "a+b/c", "keys.auth")]
    public async Task AnInvalidSubscriptionIsRefused(string endpoint, string p256dh, string auth, string field)
    {
        using var client = api.CreateClient();
        using var response = await SendAsync(client, _subscribe, _anna, new { endpoint, keys = new { p256dh, auth } });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.True(body.GetProperty("errors").TryGetProperty(field, out _), $"no error for {field}");
        Assert.Empty(await BrowsersAsync());
    }

    [Fact]
    public async Task AGuestSubscribesNothing()
    {
        using var client = api.CreateClient();
        using var subscribe = await SendAsync(client, _subscribe, null, Subscription(_endpoint, "key"));
        using var remove = await SendAsync(client, _remove, null, new { endpoint = _endpoint });

        Assert.Equal(HttpStatusCode.Unauthorized, subscribe.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, remove.StatusCode);
        Assert.Empty(await BrowsersAsync());
    }

    private static object Subscription(string endpoint, string p256dh) =>
        new { endpoint, expirationTime = (long?)null, keys = new { p256dh, auth = "auth-1" } };

    private async Task<List<WebPushSubscription>> BrowsersAsync()
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<NotificationsDbContext>().PushSubscriptions.AsNoTracking()
            .ToListAsync(Ct);
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, string path, Guid? account, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        if (account is { } id)
        {
            request.As(id.ToString("D"));
        }

        return await client.SendAsync(request, Ct);
    }
}

/// <summary>E12-06 (ADR-0200): with push off, as by default, the key is not given out and no browser is saved.</summary>
public sealed class WebPushOffApiTests(NotificationsApi api) : IClassFixture<NotificationsApi>, IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await api.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task NoKeyAndNoSubscription()
    {
        using var client = api.CreateClient();
        using var key = await client.GetAsync("/api/v1/notifications/push/key", Ct);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/notifications/me/push-subscriptions")
        {
            Content = JsonContent.Create(new
            {
                endpoint = "https://push.example.test/send/1",
                keys = new { p256dh = "key", auth = "auth" },
            }),
        };
        request.As(Guid.CreateVersion7().ToString("D"));
        using var subscribe = await client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.NotFound, key.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, subscribe.StatusCode);
    }
}
