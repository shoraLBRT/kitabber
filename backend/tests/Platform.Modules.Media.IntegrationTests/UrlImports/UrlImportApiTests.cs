using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Http.Outbound;
using Platform.Modules.Media.Contracts;
using Platform.Modules.Media.LinkPreviews;
using Platform.Modules.Media.Storage;
using Platform.Modules.Media.UrlImports;
using Platform.Testing.Api;
using Platform.Testing.Containers;

namespace Platform.Modules.Media.IntegrationTests.UrlImports;

/// <summary>
/// The Api host with the Media module on PostgreSQL and Redis in Testcontainers, the in-memory object storage and the
/// test sign-in; its link client resolves names by the <see cref="PictureSite"/> and may reach that site on 127.0.0.1.
/// </summary>
public sealed class UrlImportApi : IntegrationApiFactory
{
    public const int PermitLimit = 5;

    public UrlImportApi(PostgresFixture postgres, RedisFixture redis)
        : base(postgres, redis)
    {
        // The site has to listen before the host is configured: its port goes into the settings.
        Site = PictureSite.StartAsync(CancellationToken.None).GetAwaiter().GetResult();
        WithModule(services =>
        {
            services.AddTestAuthentication();
            services.AddSingleton<IDnsResolver>(Site.Resolver);
            services.AddSingleton(Site.Connector);
        });
        WithSetting(MediaSettings.ImageMaxBytesKey, PictureSite.ImageLimit.ToString(CultureInfo.InvariantCulture));
        WithSetting(LinkPreviewSettings.AllowedPortsKey, $"80,443,{Site.Port}");
        WithSetting($"RateLimiting:Policies:{UrlImportSettings.Policy}:PermitLimit", PermitLimit.ToString(CultureInfo.InvariantCulture));
    }

    public PictureSite Site { get; }

    public InMemoryObjectStorage Storage => Services.GetRequiredService<InMemoryObjectStorage>();

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        await Site.DisposeAsync();
    }
}

/// <summary>
/// E06-09 (ADR-0143): <c>POST /api/v1/media/from-url</c> copies a picture into the storage as the caller's own upload
/// and answers like <c>POST /api/v1/media</c>; internal addresses and redirects to them, anything that is not a picture
/// and a picture over the image limit are refused, and nothing is stored then. The contract
/// <see cref="IMediaImports"/> does the same for other modules.
/// </summary>
public sealed class UrlImportApiTests(UrlImportApi api) : IClassFixture<UrlImportApi>, IAsyncLifetime
{
    private HttpClient _client = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await api.ResetAsync();
        api.Storage.Clear();
        _client = api.CreateClient();
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task APictureAtALinkIsCopiedIntoTheStorageAsTheCallersUpload()
    {
        var owner = NewAccount();
        var picture = Pictures.Png(32, 24);

        using var response = await ImportAsync(owner, api.Site.Url("/pictures/real.png").ToString());

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("image", body.GetProperty("kind").GetString());
        Assert.Equal("image/png", body.GetProperty("contentType").GetString());
        Assert.Equal(picture.Length, body.GetProperty("size").GetInt64());
        Assert.Equal("real.png", body.GetProperty("fileName").GetString());
        Assert.StartsWith("data:image/webp;base64,", body.GetProperty("preview").GetProperty("image").GetString(), StringComparison.Ordinal);

        var file = await FindAsync(body.GetProperty("id").GetGuid());
        Assert.Equal(owner, file.OwnerAccountId);
        Assert.Matches("^originals/[0-9a-f]{32}$", file.StorageKey);
        await using var original = (await api.Storage.OpenReadAsync(file.StorageKey, Ct))!;
        using var copy = new MemoryStream();
        await original.CopyToAsync(copy, Ct);
        Assert.Equal(picture, copy.ToArray());
    }

    [Fact]
    public async Task ANameWhoseExtensionNamesAnotherFormatIsDropped()
    {
        // PNG bytes at cat.jpg: the picture is kept, the misleading name is not.
        using var response = await ImportAsync(NewAccount(), api.Site.Url("/pictures/cat.jpg").ToString());

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("image/png", body.GetProperty("contentType").GetString());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("fileName").ValueKind);
    }

    [Theory]
    [InlineData("http://intranet.test:{0}/secret.png")]
    [InlineData("http://pictures.test:{0}/to-metadata")]
    [InlineData("http://pictures.test:{0}/to-loopback")]
    [InlineData("http://pictures.test:{0}/to-intranet")]
    public async Task InternalAddressesAndRedirectsToThemAreRefusedWithOneAnswer(string pattern)
    {
        var url = string.Format(CultureInfo.InvariantCulture, pattern, api.Site.Port);

        using var response = await ImportAsync(NewAccount(), url);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(UrlImportEndpoints.UnavailableCode, await CodeOf(response));
        Assert.False(api.Site.WasHit("/secret.png"));
        await AssertNothingStoredAsync();
    }

    [Theory]
    [InlineData("/pictures/fake.png")]
    [InlineData("/pictures/report.pdf")]
    public async Task WhatIsNotAPictureIsRefused(string path)
    {
        using var response = await ImportAsync(NewAccount(), api.Site.Url(path).ToString());

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        Assert.Equal(Uploads.UploadEndpoints.UnsupportedTypeCode, await CodeOf(response));
        await AssertNothingStoredAsync();
    }

    [Fact]
    public async Task APictureOverTheImageLimitIsRefused()
    {
        using var response = await ImportAsync(NewAccount(), api.Site.Url("/pictures/big.png").ToString());

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal(Uploads.UploadEndpoints.TooLargeCode, await CodeOf(response));
        await AssertNothingStoredAsync();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not a link")]
    [InlineData("ftp://pictures.test/cat.png")]
    [InlineData("http://127.0.0.1/secret.png")]
    [InlineData("http://169.254.169.254/latest/meta-data/")]
    public async Task ALinkThatBreaksTheRulesOrNamesAnInternalLiteralIsAValidationError(string? url)
    {
        using var response = await ImportAsync(NewAccount(), url);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("validation_failed", await CodeOf(response));
    }

    [Fact]
    public async Task UploadByLinkNeedsSignIn()
    {
        using var response = await ImportAsync(null, api.Site.Url("/pictures/at-limit.png").ToString());

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.False(api.Site.WasHit("/pictures/at-limit.png"));
    }

    [Fact]
    public async Task UploadsByLinkAreRateLimitedPerAccount()
    {
        var account = NewAccount();
        for (var i = 0; i < UrlImportApi.PermitLimit; i++)
        {
            using var allowed = await ImportAsync(account, "not a link");
            Assert.Equal(HttpStatusCode.BadRequest, allowed.StatusCode);
        }

        using var limited = await ImportAsync(account, "not a link");
        using var other = await ImportAsync(NewAccount(), "not a link");

        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, other.StatusCode);
    }

    [Fact]
    public async Task AnotherModuleCopiesAPictureThroughTheContract()
    {
        var owner = NewAccount();
        await using var scope = api.Services.CreateAsyncScope();
        var imports = scope.ServiceProvider.GetRequiredService<IMediaImports>();

        var copied = await imports.ImportFromUrlAsync(owner, api.Site.Url("/to-cat"), Ct);
        var blocked = await imports.ImportFromUrlAsync(owner, api.Site.Url("/to-metadata"), Ct);

        Assert.Null(copied.Failure);
        Assert.Equal((owner, MediaFileKind.Image, "image/png"), (copied.File!.OwnerAccountId, copied.File.Kind, copied.File.ContentType));
        Assert.Equal(new MediaImport(null, MediaImportFailure.Unavailable), blocked);
        Assert.Equal(owner, (await FindAsync(copied.File.Id)).OwnerAccountId);
    }

    private Guid NewAccount() => Guid.CreateVersion7(api.Time.GetUtcNow());

    private async Task<HttpResponseMessage> ImportAsync(Guid? account, string? url)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/media/from-url")
        {
            Content = JsonContent.Create(new { url }),
        };
        if (account is { } id)
        {
            request.As(id.ToString("D"));
        }

        return await _client.SendAsync(request, Ct);
    }

    private async Task<MediaFile> FindAsync(Guid id)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MediaDbContext>();
        return await db.Files.AsNoTracking().SingleAsync(f => f.Id == id, Ct);
    }

    private async Task AssertNothingStoredAsync()
    {
        Assert.Empty(api.Storage.Keys);
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MediaDbContext>();
        Assert.Equal(0, await db.Files.CountAsync(Ct));
    }

    private static async Task<string?> CodeOf(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("code").GetString();
}
