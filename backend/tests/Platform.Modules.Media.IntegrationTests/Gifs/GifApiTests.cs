using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Media.Gifs;
using Platform.Modules.Media.Storage;
using Platform.Testing.Api;
using Platform.Testing.Containers;

namespace Platform.Modules.Media.IntegrationTests.Gifs;

/// <summary>The Api host with the Media module on PostgreSQL and Redis, the fake GIF provider and a cap of three favourites.</summary>
public sealed class GifApi : IntegrationApiFactory
{
    public const int MaxFavourites = 3;

    public GifApi(PostgresFixture postgres, RedisFixture redis)
        : base(postgres, redis)
    {
        WithModule(services => services.AddTestAuthentication());
        WithSetting(GifSettings.MaxFavouritesKey, "3");
        WithSetting(GifSettings.PageSizeKey, "4");
    }

    public FakeGifProvider Provider => Services.GetRequiredService<FakeGifProvider>();

    public InMemoryObjectStorage Storage => Services.GetRequiredService<InMemoryObjectStorage>();
}

/// <summary>The Api host with Tenor and no key: the GIF search is off.</summary>
public sealed class GifsOffApi : IntegrationApiFactory
{
    public GifsOffApi(PostgresFixture postgres, RedisFixture redis)
        : base(postgres, redis)
    {
        WithModule(services => services.AddTestAuthentication());
        WithSetting(GifSettings.ProviderKey, nameof(GifProviderKind.Tenor));
        WithSetting(GifSettings.ApiKeyKey, string.Empty);
    }
}

/// <summary>
/// E06-11 (ADR-0162): the GIF search goes through the provider for a signed-in account and hands out signed
/// references; the preview is passed on by the API, a picked GIF becomes the caller's own upload, and the favourites
/// are kept per account up to the cap.
/// </summary>
public sealed class GifApiTests(GifApi api) : IClassFixture<GifApi>, IAsyncLifetime
{
    private HttpClient _client = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        api.Storage.Clear();
        api.Provider.Clear();
        _client = api.CreateClient();
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task TheStatusSaysTheSearchIsOn()
    {
        var status = await _client.GetFromJsonAsync<JsonElement>("/api/v1/gifs/status", Ct);

        Assert.True(status.GetProperty("enabled").GetBoolean());
    }

    [Fact]
    public async Task TheSearchNeedsASignedInAccount()
    {
        using var response = await SendAsync(HttpMethod.Get, "/api/v1/gifs/search?q=кот", null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(api.Provider.Searches);
    }

    [Fact]
    public async Task ASearchGoesThroughTheProviderAndPagesWithItsCursor()
    {
        var account = NewAccount();

        var first = await SearchAsync(account, "?q=кот");
        var items = first.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(4, items.Count);
        Assert.All(items, i => Assert.Contains("Кот", i.GetProperty("title").GetString(), StringComparison.Ordinal));
        Assert.All(items, i => Assert.False(i.GetProperty("favourite").GetBoolean()));
        Assert.Equal((480, 270), (items[0].GetProperty("width").GetInt32(), items[0].GetProperty("height").GetInt32()));
        // The browser gets a reference, never the provider's address.
        Assert.DoesNotContain(FakeGifProvider.MediaHost, first.GetRawText(), StringComparison.Ordinal);
        var next = first.GetProperty("next").GetString();
        Assert.Equal("4", next);

        var second = await SearchAsync(account, "?q=кот&cursor=" + next);

        Assert.NotEqual(items[0].GetProperty("id").GetString(), second.GetProperty("items")[0].GetProperty("id").GetString());
        Assert.Equal(new (string?, string?)[] { ("кот", null), ("кот", "4") }, api.Provider.Searches);
    }

    [Fact]
    public async Task WithoutAQueryTheTrendingGifsCome()
    {
        var page = await SearchAsync(NewAccount(), string.Empty);

        Assert.Equal(4, page.GetProperty("items").GetArrayLength());
        Assert.Equal(new (string?, string?)[] { (null, null) }, api.Provider.Searches);
    }

    [Fact]
    public async Task NothingFoundIsAnEmptyPage()
    {
        var page = await SearchAsync(NewAccount(), "?q=нет-такого");

        Assert.Equal(0, page.GetProperty("items").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, page.GetProperty("next").ValueKind);
    }

    [Fact]
    public async Task ATooLongQueryIsAValidationError()
    {
        using var response = await SendAsync(HttpMethod.Get, "/api/v1/gifs/search?q=" + new string('к', 101), NewAccount());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(api.Provider.Searches);
    }

    [Fact]
    public async Task AProviderThatDoesNotAnswerIsOneAnswer()
    {
        api.Provider.Failing = true;

        using var response = await SendAsync(HttpMethod.Get, "/api/v1/gifs/search?q=кот", NewAccount());

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(GifEndpoints.UnavailableCode, await CodeOf(response));
    }

    [Fact]
    public async Task ThePreviewIsPassedOnByTheApiAndCached()
    {
        var reference = await FirstRefAsync(NewAccount());

        using var response = await _client.GetAsync("/api/v1/gifs/preview?ref=" + Uri.EscapeDataString(reference), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("image/gif", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("private", response.Headers.CacheControl?.ToString(), StringComparison.Ordinal);
        Assert.Equal(FakeGifProvider.GifBytes, await response.Content.ReadAsByteArrayAsync(Ct));

        using var again = await _client.GetAsync("/api/v1/gifs/preview?ref=" + Uri.EscapeDataString(reference), Ct);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(1, api.Provider.Downloads);
    }

    [Theory]
    [InlineData("")]
    [InlineData("made-up")]
    [InlineData("eyJpIjoiZmFrZS0xIn0.AAAA")]
    public async Task AReferenceTheApiDidNotSignShowsNothing(string reference)
    {
        using var response = await _client.GetAsync("/api/v1/gifs/preview?ref=" + Uri.EscapeDataString(reference), Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(0, api.Provider.Downloads);
    }

    [Fact]
    public async Task APickedGifBecomesTheCallersOwnUpload()
    {
        var account = NewAccount();
        var reference = await FirstRefAsync(account);

        using var response = await SendAsync(HttpMethod.Post, "/api/v1/gifs/pick", account, new { @ref = reference });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("image", body.GetProperty("kind").GetString());
        Assert.Equal("image/gif", body.GetProperty("contentType").GetString());
        await using var scope = api.Services.CreateAsyncScope();
        var file = await scope.ServiceProvider.GetRequiredService<MediaDbContext>().Files.AsNoTracking()
            .SingleAsync(f => f.Id == body.GetProperty("id").GetGuid(), Ct);
        Assert.Equal(account, file.OwnerAccountId);
        await using var original = (await api.Storage.OpenReadAsync(file.StorageKey, Ct))!;
        using var copy = new MemoryStream();
        await original.CopyToAsync(copy, Ct);
        Assert.Equal(FakeGifProvider.GifBytes, copy.ToArray());
    }

    [Fact]
    public async Task PickingNeedsASignedInAccountAndASignedReference()
    {
        var reference = await FirstRefAsync(NewAccount());

        using var anonymous = await SendAsync(HttpMethod.Post, "/api/v1/gifs/pick", null, new { @ref = reference });
        using var madeUp = await SendAsync(HttpMethod.Post, "/api/v1/gifs/pick", NewAccount(), new { @ref = "made-up" });

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, madeUp.StatusCode);
        Assert.Equal(0, api.Provider.Downloads);
    }

    [Fact]
    public async Task APickTheProviderCannotServeStoresNothing()
    {
        var account = NewAccount();
        var reference = await FirstRefAsync(account);
        api.Provider.Failing = true;

        using var response = await SendAsync(HttpMethod.Post, "/api/v1/gifs/pick", account, new { @ref = reference });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(GifEndpoints.UnavailableCode, await CodeOf(response));
        Assert.Empty(api.Storage.Keys);
    }

    [Fact]
    public async Task FavouritesAreKeptPerAccountNewestFirstAndRemoved()
    {
        var account = NewAccount();
        var page = await SearchAsync(account, string.Empty);
        var first = page.GetProperty("items")[0];
        var second = page.GetProperty("items")[1];

        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(HttpMethod.Put, "/api/v1/gifs/favourites", account, new { @ref = first.GetProperty("ref").GetString() }));
        api.Time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(HttpMethod.Put, "/api/v1/gifs/favourites", account, new { @ref = second.GetProperty("ref").GetString() }));
        // Keeping it again changes nothing.
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(HttpMethod.Put, "/api/v1/gifs/favourites", account, new { @ref = first.GetProperty("ref").GetString() }));

        var kept = await FavouritesAsync(account);
        Assert.Equal(
            [second.GetProperty("id").GetString(), first.GetProperty("id").GetString()],
            kept.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetString()).ToList());
        Assert.All(kept.GetProperty("items").EnumerateArray(), i => Assert.True(i.GetProperty("favourite").GetBoolean()));
        Assert.True((await SearchAsync(account, string.Empty)).GetProperty("items")[0].GetProperty("favourite").GetBoolean());
        Assert.Equal(0, (await FavouritesAsync(NewAccount())).GetProperty("items").GetArrayLength());

        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(HttpMethod.Delete, "/api/v1/gifs/favourites/" + first.GetProperty("id").GetString(), account));
        Assert.Equal(1, (await FavouritesAsync(account)).GetProperty("items").GetArrayLength());

        // A favourite's reference is fresh and picks like one of the search.
        var fresh = (await FavouritesAsync(account)).GetProperty("items")[0].GetProperty("ref").GetString();
        Assert.Equal(HttpStatusCode.Created, await StatusOfAsync(HttpMethod.Post, "/api/v1/gifs/pick", account, new { @ref = fresh }));
    }

    [Fact]
    public async Task OneFavouriteOverTheCapIsAConflict()
    {
        var account = NewAccount();
        var items = new List<string>();
        foreach (var cursor in new[] { string.Empty, "?cursor=4" })
        {
            items.AddRange((await SearchAsync(account, cursor)).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("ref").GetString()!));
        }

        foreach (var reference in items.Take(GifApi.MaxFavourites))
        {
            Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(HttpMethod.Put, "/api/v1/gifs/favourites", account, new { @ref = reference }));
        }

        using var response = await SendAsync(HttpMethod.Put, "/api/v1/gifs/favourites", account, new { @ref = items[GifApi.MaxFavourites] });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(GifEndpoints.FavouritesFullCode, await CodeOf(response));
        Assert.Equal(GifApi.MaxFavourites, (await FavouritesAsync(account)).GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task FavouritesNeedASignedInAccount()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusOfAsync(HttpMethod.Get, "/api/v1/gifs/favourites", null));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusOfAsync(HttpMethod.Put, "/api/v1/gifs/favourites", null, new { @ref = "x" }));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusOfAsync(HttpMethod.Delete, "/api/v1/gifs/favourites/fake-1", null));
    }

    private Guid NewAccount() => Guid.CreateVersion7(api.Time.GetUtcNow());

    private async Task<JsonElement> SearchAsync(Guid account, string query)
    {
        using var response = await SendAsync(HttpMethod.Get, "/api/v1/gifs/search" + query, account);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private async Task<JsonElement> FavouritesAsync(Guid account)
    {
        using var response = await SendAsync(HttpMethod.Get, "/api/v1/gifs/favourites", account);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private async Task<string> FirstRefAsync(Guid account) =>
        (await SearchAsync(account, string.Empty)).GetProperty("items")[0].GetProperty("ref").GetString()!;

    private async Task<HttpStatusCode> StatusOfAsync(HttpMethod method, string path, Guid? account, object? body = null)
    {
        using var response = await SendAsync(method, path, account, body);
        return response.StatusCode;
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

    private static async Task<string?> CodeOf(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("code").GetString();
}

/// <summary>E06-11 (ADR-0162): without the provider's key the status says off and every other route is 404.</summary>
public sealed class GifsOffApiTests(GifsOffApi api) : IClassFixture<GifsOffApi>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task WithoutAKeyTheSearchIsOff()
    {
        using var client = api.CreateClient();
        var account = Guid.CreateVersion7(api.Time.GetUtcNow()).ToString("D");

        var status = await client.GetFromJsonAsync<JsonElement>("/api/v1/gifs/status", Ct);
        Assert.False(status.GetProperty("enabled").GetBoolean());

        foreach (var path in new[] { "/api/v1/gifs/search?q=кот", "/api/v1/gifs/favourites" })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.As(account);
            using var response = await client.SendAsync(request, Ct);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal(GifEndpoints.DisabledCode, (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("code").GetString());
        }
    }
}
