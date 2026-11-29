using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Media.Contracts;
using Platform.Modules.Media.IntegrationTests.UrlImports;
using Platform.Modules.Media.LinkCards;
using Platform.Modules.Media.LinkPreviews;
using Platform.Modules.Media.Uploads;
using Platform.Testing.Api;

namespace Platform.Modules.Media.IntegrationTests.LinkCards;

/// <summary>
/// E05-13 (ADR-0144): <c>POST /api/v1/link-cards</c> and the contract <see cref="ILinkCards"/>. The server reads the
/// link (the fake fetcher of ADR-0138, never the network), copies its picture from the local <see cref="PictureSite"/>
/// as the caller's upload and keeps the card; a link without a preview gets no card and nothing is kept.
/// </summary>
public sealed class LinkCardApiTests(UrlImportApi api) : IClassFixture<UrlImportApi>, IAsyncLifetime
{
    private HttpClient _client = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private FakeLinkPreviewFetcher Fetcher => api.Services.GetRequiredService<FakeLinkPreviewFetcher>();

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        api.Storage.Clear();
        Fetcher.Clear();
        _client = api.CreateClient();
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task TheServerMakesTheCardAndCopiesItsPictureAsTheCallersUpload()
    {
        var owner = NewAccount();
        var link = Page("/article", "/pictures/real.png");

        using var response = await MakeAsync(owner, link + "#comments");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var card = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(link, card.GetProperty("url").GetString());
        Assert.Equal("news.test", card.GetProperty("host").GetString());
        Assert.Equal("Заголовок статьи", card.GetProperty("title").GetString());
        Assert.Equal("Описание статьи", card.GetProperty("description").GetString());
        Assert.Equal("Новости", card.GetProperty("siteName").GetString());
        var image = card.GetProperty("image").GetGuid();
        // The editor shows the copy through the signed delivery links, never the third-party address.
        Assert.DoesNotContain("pictures.test", card.GetProperty("imageUrl").GetString(), StringComparison.Ordinal);

        var file = await FindFileAsync(image);
        Assert.Equal(owner, file.OwnerAccountId);
        Assert.Equal(MediaKind.Image, file.Kind);
        Assert.True(api.Site.WasHit("/pictures/real.png"));
    }

    [Fact]
    public async Task TheSameLinkGivesTheKeptCardWithoutReadingOrCopyingAgain()
    {
        var owner = NewAccount();
        var link = Page("/again", "/pictures/real.png");
        using var first = await MakeAsync(owner, link);
        var image = (await first.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("image").GetGuid();
        var reads = Fetcher.Calls;
        var hits = api.Site.Hits;

        await using var scope = api.Services.CreateAsyncScope();
        var card = await scope.ServiceProvider.GetRequiredService<ILinkCards>().ResolveAsync(owner, new Uri(link), Ct);

        Assert.Equal(image, card!.ImageMediaId);
        Assert.Equal(reads, Fetcher.Calls);
        Assert.Equal(hits, api.Site.Hits);
        Assert.Equal(1, await CountAsync(db => db.Files));
    }

    [Fact]
    public async Task EveryAccountGetsItsOwnCopyOfThePicture()
    {
        var link = Page("/shared", "/pictures/real.png");
        var first = NewAccount();
        var second = Guid.CreateVersion7(api.Time.GetUtcNow().AddSeconds(1));

        using var mine = await MakeAsync(first, link);
        using var theirs = await MakeAsync(second, link);

        var mineImage = (await mine.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("image").GetGuid();
        var theirImage = (await theirs.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("image").GetGuid();
        Assert.NotEqual(mineImage, theirImage);
        Assert.Equal(second, (await FindFileAsync(theirImage)).OwnerAccountId);
    }

    [Fact]
    public async Task APictureThatCannotBeCopiedLeavesACardWithoutOne()
    {
        using var response = await MakeAsync(NewAccount(), Page("/no-picture", "/pictures/fake.png"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var card = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("Заголовок статьи", card.GetProperty("title").GetString());
        Assert.Equal(JsonValueKind.Null, card.GetProperty("image").ValueKind);
        Assert.Equal(JsonValueKind.Null, card.GetProperty("imageUrl").ValueKind);
        Assert.Equal(0, await CountAsync(db => db.Files));
    }

    [Fact]
    public async Task ALinkWithoutAPreviewGetsNoCardAndNothingIsKept()
    {
        var link = new Uri("https://down.test/page");
        Fetcher.Fail(link);

        using var response = await MakeAsync(NewAccount(), link.AbsoluteUri);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(LinkCardEndpoints.UnavailableCode, await CodeOf(response));
        Assert.Equal(0, await CountAsync(db => db.LinkCards));
    }

    [Fact]
    public async Task AnInvalidLinkIsAValidationErrorAndAGuestIsRefused()
    {
        using var invalid = await MakeAsync(NewAccount(), "javascript:alert(1)");
        using var guest = await MakeAsync(null, "https://news.test/page");

        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, guest.StatusCode);
        Assert.Equal(0, Fetcher.Calls);
    }

    // A page of news.test whose preview names a picture on the local site.
    private string Page(string path, string picture)
    {
        var url = $"https://news.test{path}";
        Fetcher.Set(new LinkPreview(
            url, "news.test", "Заголовок статьи", "Описание статьи", "Новости",
            api.Site.Url(picture).AbsoluteUri, null, null, null));
        return url;
    }

    private Guid NewAccount() => Guid.CreateVersion7(api.Time.GetUtcNow());

    private async Task<HttpResponseMessage> MakeAsync(Guid? account, string url)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/link-cards")
        {
            Content = JsonContent.Create(new { url }),
        };
        if (account is { } id)
        {
            request.As(id.ToString("D"));
        }

        return await _client.SendAsync(request, Ct);
    }

    private async Task<MediaFile> FindFileAsync(Guid id)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MediaDbContext>();
        return await db.Files.AsNoTracking().SingleAsync(f => f.Id == id, Ct);
    }

    private async Task<int> CountAsync<T>(Func<MediaDbContext, IQueryable<T>> set)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await set(scope.ServiceProvider.GetRequiredService<MediaDbContext>()).CountAsync(Ct);
    }

    private static async Task<string?> CodeOf(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("code").GetString();
}
