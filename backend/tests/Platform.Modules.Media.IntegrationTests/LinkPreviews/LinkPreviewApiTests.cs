using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Platform.Modules.Media.LinkPreviews;
using Platform.Testing.Api;

namespace Platform.Modules.Media.IntegrationTests.LinkPreviews;

/// <summary>The API host in process with the fake fetcher and the cache in memory: no Docker, no network.</summary>
public sealed class LinkPreviewApi : PlatformApiFactory
{
    public const int PermitLimit = 3;

    public LinkPreviewApi()
    {
        WithModule(services => services.AddTestAuthentication());
        WithSetting($"RateLimiting:Policies:{LinkPreviewSettings.Policy}:PermitLimit", PermitLimit.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    public FakeLinkPreviewFetcher Fetcher => Services.GetRequiredService<FakeLinkPreviewFetcher>();
}

/// <summary>
/// E06-10 (ADR-0138): <c>GET /api/v1/link-preview</c> is for a signed-in account, checks the link, gives one answer for
/// any link without a preview, keeps the result in the cache and is rate limited per account.
/// </summary>
public sealed class LinkPreviewApiTests(LinkPreviewApi api) : IClassFixture<LinkPreviewApi>, IAsyncLifetime
{
    private HttpClient _client = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync()
    {
        _client = api.CreateClient();
        api.Fetcher.Clear();
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task ASignedInAuthorGetsTheCardOfALink()
    {
        var url = "https://example.org/a/" + Guid.NewGuid().ToString("N");
        api.Fetcher.Set(new LinkPreview(url, "example.org", "Title", "About", "Example", "https://example.org/c.png", null, null, null));

        using var response = await GetAsync(Guid.NewGuid(), url);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(("Title", "About", "example.org"), (
            body.GetProperty("title").GetString(), body.GetProperty("description").GetString(), body.GetProperty("host").GetString()));
        Assert.Equal(JsonValueKind.Null, body.GetProperty("embedUrl").ValueKind);
    }

    [Fact]
    public async Task AGuestGetsNoPreview()
    {
        using var response = await GetAsync(null, "https://example.org/");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, api.Fetcher.Calls);
    }

    [Theory]
    [InlineData("ftp://example.org/")]
    [InlineData("http://127.0.0.1/")]
    [InlineData("http://169.254.169.254/latest/meta-data/")]
    [InlineData("http://[::1]/")]
    [InlineData("https://user:pass@example.org/")]
    [InlineData("not a link")]
    public async Task ALinkThatBreaksTheRulesIsAValidationErrorAndIsNeverRead(string url)
    {
        using var response = await GetAsync(Guid.NewGuid(), url);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.True(body.GetProperty("errors").TryGetProperty("url", out _));
        Assert.Equal(0, api.Fetcher.Calls);
    }

    [Fact]
    public async Task ALinkWithoutAPreviewGetsOneAnswerWhateverTheReason()
    {
        var blocked = new Uri("https://inside.example/" + Guid.NewGuid().ToString("N"));
        var slow = new Uri("https://slow.example/" + Guid.NewGuid().ToString("N"));
        api.Fetcher.Fail(blocked, LinkPreviewFailure.Blocked);
        api.Fetcher.Fail(slow, LinkPreviewFailure.TimedOut);
        var account = Guid.NewGuid();

        foreach (var url in (Uri[])[blocked, slow])
        {
            using var response = await GetAsync(account, url.AbsoluteUri);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
            Assert.Equal(LinkPreviewEndpoints.UnavailableCode, body.GetProperty("code").GetString());
        }
    }

    [Fact]
    public async Task TheSameLinkIsReadOnceForEveryone()
    {
        var url = "https://example.org/cached/" + Guid.NewGuid().ToString("N");

        using (var first = await GetAsync(Guid.NewGuid(), url))
        using (var second = await GetAsync(Guid.NewGuid(), url + "#fragment"))
        {
            Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (first.StatusCode, second.StatusCode));
        }

        Assert.Equal(1, api.Fetcher.Calls);
    }

    [Fact]
    public async Task AnAccountIsRateLimited()
    {
        var account = Guid.NewGuid();
        for (var i = 0; i < LinkPreviewApi.PermitLimit; i++)
        {
            using var allowed = await GetAsync(account, $"https://example.org/limit/{i}");
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        }

        using var refused = await GetAsync(account, "https://example.org/limit/over");
        using var other = await GetAsync(Guid.NewGuid(), "https://example.org/limit/other");

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.Equal(HttpStatusCode.OK, other.StatusCode);
    }

    private async Task<HttpResponseMessage> GetAsync(Guid? account, string url)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/link-preview?url=" + Uri.EscapeDataString(url));
        if (account is { } id)
        {
            request.As(id.ToString("D"));
        }

        return await _client.SendAsync(request, Ct);
    }
}

/// <summary>E06-10 (ADR-0138): the cache keeps a preview for a day and a failure for minutes, by the platform clock.</summary>
public sealed class LinkPreviewCacheTests
{
    private readonly FakeLinkPreviewFetcher _fetcher = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero));
    private readonly LinkPreviewCache _cache;

    public LinkPreviewCacheTests() =>
        _cache = new LinkPreviewCache(
            _fetcher, new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())), _time,
            NullLogger<LinkPreviewCache>.Instance);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task APreviewIsKeptForItsLifetime()
    {
        var url = new Uri("https://example.org/a");

        var first = await _cache.GetAsync(url, Ct);
        _time.Advance(LinkPreviewCache.Lifetime - TimeSpan.FromMinutes(1));
        var second = await _cache.GetAsync(url, Ct);

        Assert.Equal(first, second);
        Assert.Equal(1, _fetcher.Calls);
        _time.Advance(TimeSpan.FromMinutes(2));
        await _cache.GetAsync(url, Ct);
        Assert.Equal(2, _fetcher.Calls);
    }

    [Fact]
    public async Task AFailureIsKeptBrieflyAndThenTheLinkIsReadAgain()
    {
        var url = new Uri("https://example.org/down");
        _fetcher.Fail(url);

        Assert.Null(await _cache.GetAsync(url, Ct));
        Assert.Null(await _cache.GetAsync(url, Ct));
        Assert.Equal(1, _fetcher.Calls);

        _time.Advance(LinkPreviewCache.FailureLifetime + TimeSpan.FromSeconds(1));
        await _cache.GetAsync(url, Ct);
        Assert.Equal(2, _fetcher.Calls);
    }

    [Fact]
    public async Task WhenTheCacheFailsTheLinkIsStillRead()
    {
        var cache = new LinkPreviewCache(_fetcher, new BrokenCache(), _time, NullLogger<LinkPreviewCache>.Instance);

        Assert.NotNull(await cache.GetAsync(new Uri("https://example.org/b"), Ct));
    }

    private sealed class BrokenCache : IDistributedCache
    {
        public byte[]? Get(string key) => throw new InvalidOperationException("down");
        public Task<byte[]?> GetAsync(string key, CancellationToken token = default) => throw new InvalidOperationException("down");
        public void Refresh(string key) => throw new InvalidOperationException("down");
        public Task RefreshAsync(string key, CancellationToken token = default) => throw new InvalidOperationException("down");
        public void Remove(string key) => throw new InvalidOperationException("down");
        public Task RemoveAsync(string key, CancellationToken token = default) => throw new InvalidOperationException("down");
        public void Set(string key, byte[] value, DistributedCacheEntryOptions options) => throw new InvalidOperationException("down");

        public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default) =>
            throw new InvalidOperationException("down");
    }
}
