using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Caching;
using Platform.Realtime;
using Platform.Testing.Api;
using Platform.Testing.Realtime;

namespace Platform.Api.IntegrationTests;

/// <summary>
/// E04-09 (#213, ADR-0231) on real Redis: the «онлайн» status goes over the realtime channel, across API instances and
/// tabs; a change of page does not blink, a dead instance leaves nobody online. Here everyone may see everyone: the real
/// rules are in the Blogs module (PresenceApiTests).
/// </summary>
public sealed class PresenceIntegrationTests(RealtimeRedis redis) : IClassFixture<RealtimeRedis>, IAsyncLifetime
{
    private readonly List<IAsyncDisposable> _disposables = [];
    private readonly Guid _anna = Guid.NewGuid();
    private readonly Guid _boris = Guid.NewGuid();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        foreach (var disposable in Enumerable.Reverse(_disposables))
        {
            await disposable.DisposeAsync();
        }
    }

    [Fact]
    public async Task TheStatusChangesOverTheChannelAcrossInstances()
    {
        var first = Instance();
        var second = Instance();
        var boris = await ConnectAsync(first, _boris);

        await boris.SubscribeAsync(RealtimeTopic.Presence(_anna), Ct);
        Assert.False(await boris.NextPresenceAsync(_anna, Ct));

        await ConnectAsync(second, _anna);
        await Monitor(first).RefreshAsync(Ct);
        Assert.True(await boris.NextPresenceAsync(_anna, Ct));

        // Nothing changed: nothing is sent.
        await Monitor(first).RefreshAsync(Ct);
        Assert.False(boris.HasMore);
    }

    [Fact]
    public async Task AChangeOfPageDoesNotBlinkAndAClosedSiteGoesOfflineAfterTheGracePeriod()
    {
        var api = Instance();
        var boris = await ConnectAsync(api, _boris);
        var page = await ConnectAsync(api, _anna);
        await boris.SubscribeAsync(RealtimeTopic.Presence(_anna), Ct);
        Assert.True(await boris.NextPresenceAsync(_anna, Ct));

        await page.DisposeAsync();
        await Monitor(api).RefreshAsync(Ct);
        var next = await ConnectAsync(api, _anna);
        await Monitor(api).RefreshAsync(Ct);
        Assert.False(boris.HasMore);

        await next.DisposeAsync();
        await Monitor(api).RefreshAsync(Ct);
        Assert.False(boris.HasMore);
        api.Time.Advance(PresenceMonitor.GracePeriod);
        await Monitor(api).RefreshAsync(Ct);
        Assert.False(await boris.NextPresenceAsync(_anna, Ct));
    }

    [Fact]
    public async Task OneOfSeveralTabsKeepsThePersonOnline()
    {
        var api = Instance();
        var closed = await ConnectAsync(api, _anna);
        await ConnectAsync(api, _anna);
        await closed.DisposeAsync();

        // Longer than one mark lives, renewed as the service does it.
        for (var passed = TimeSpan.Zero; passed <= PresenceMonitor.GracePeriod; passed += PresenceMonitor.Interval)
        {
            api.Time.Advance(PresenceMonitor.Interval);
            await Monitor(api).RenewAsync(Ct);
        }

        var boris = await ConnectAsync(api, _boris);
        await boris.SubscribeAsync(RealtimeTopic.Presence(_anna), Ct);
        Assert.True(await boris.NextPresenceAsync(_anna, Ct));
    }

    [Fact]
    public async Task TheServiceRenewsAndLooksOnItsOwn()
    {
        var api = Instance();
        var boris = await ConnectAsync(api, _boris);
        await boris.SubscribeAsync(RealtimeTopic.Presence(_anna), Ct);
        Assert.False(await boris.NextPresenceAsync(_anna, Ct));
        await ConnectAsync(api, _anna);

        api.Time.Advance(PresenceMonitor.Interval);

        Assert.True(await boris.NextPresenceAsync(_anna, Ct));
    }

    [Fact]
    public async Task ADeadInstanceLeavesNobodyOnline()
    {
        var alive = Instance();
        var dying = Instance();
        var boris = await ConnectAsync(alive, _boris);
        await ConnectAsync(dying, _anna);
        await boris.SubscribeAsync(RealtimeTopic.Presence(_anna), Ct);
        Assert.True(await boris.NextPresenceAsync(_anna, Ct));

        // The clock of the instance that holds Anna stands still from here on, so it renews nothing: for the others it is
        // dead without having said goodbye.
        alive.Time.Advance(PresenceMonitor.GracePeriod);
        await Monitor(alive).RefreshAsync(Ct);

        Assert.False(await boris.NextPresenceAsync(_anna, Ct));
    }

    [Fact]
    public async Task AnUnsubscribedPageHearsNothingMore()
    {
        var api = Instance();
        var boris = await ConnectAsync(api, _boris);
        await boris.SubscribeAsync(RealtimeTopic.Presence(_anna), Ct);
        Assert.False(await boris.NextPresenceAsync(_anna, Ct));
        await boris.UnsubscribeAsync(RealtimeTopic.Presence(_anna), Ct);

        await ConnectAsync(api, _anna);
        await Monitor(api).RefreshAsync(Ct);

        // The next event of the connection is its own: an earlier one would have come before it.
        await api.Services.GetRequiredService<IRealtimePublisher>()
            .PublishAsync(RealtimeTopic.Account(_boris), "ping", null, Ct);
        Assert.Equal("ping", (await boris.NextAsync(Ct)).Type);
    }

    [Fact]
    public async Task OneConnectionCannotCollectTheStatusesOfEveryone()
    {
        var api = Instance();
        var boris = await ConnectAsync(api, _boris);
        for (var i = 0; i < PresenceMonitor.MaxWatchesPerConnection; i++)
        {
            await boris.SubscribeAsync(RealtimeTopic.Presence(Guid.NewGuid()), Ct);
        }

        var refused = await Assert.ThrowsAsync<HubException>(
            () => boris.SubscribeAsync(RealtimeTopic.Presence(_anna), Ct));
        Assert.Contains(RealtimeHub.TopicRefused, refused.Message, StringComparison.Ordinal);
    }

    private static PresenceMonitor Monitor(PlatformApiFactory api) => api.Services.GetRequiredService<PresenceMonitor>();

    private async Task<HubClient> ConnectAsync(PlatformApiFactory api, Guid account)
    {
        var client = await HubClient.ConnectAsync(api, account, Ct);
        _disposables.Add(client);
        return client;
    }

    private PlatformApiFactory Instance()
    {
        var api = new PlatformApiFactory()
            .WithSetting(CacheServiceCollectionExtensions.ProviderKey, nameof(CacheProvider.Redis))
            .WithSetting($"ConnectionStrings:{CacheServiceCollectionExtensions.RedisConnectionName}", redis.ConnectionString)
            .WithModule(services => services.AddTestAuthentication())
            .WithModule(services => services.Replace(ServiceDescriptor.Scoped<IPresenceRules, EveryoneSeesEveryone>()));
        _disposables.Add(api);
        return api;
    }

    private sealed class EveryoneSeesEveryone : IPresenceRules
    {
        public Task<IReadOnlySet<PresencePair>> VisibleAsync(
            IReadOnlyCollection<PresencePair> pairs, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlySet<PresencePair>>(pairs.ToHashSet());
    }
}
