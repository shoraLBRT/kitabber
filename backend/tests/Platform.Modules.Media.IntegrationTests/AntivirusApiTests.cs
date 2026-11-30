using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Media.Contracts;
using Platform.Modules.Media.Scanning;
using Platform.Testing.Api;
using SkiaSharp;

namespace Platform.Modules.Media.IntegrationTests;

/// <summary>
/// E06-12 (ADR-0182) through <c>POST /api/v1/media</c>: the upload does not wait for the antivirus — the EICAR test file
/// is accepted and waits for the worker, not cached meanwhile; once found infected it is neither served nor found by
/// other modules; a photo is stored without where it was taken.
/// </summary>
public sealed class AntivirusApiTests(MediaApi api) : IClassFixture<MediaApi>, IAsyncLifetime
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
    public async Task TheUploadDoesNotWaitForTheCheckAndThePendingFileIsNotCached()
    {
        var id = await UploadAsync(FakeMalwareScanner.Eicar, "eicar.txt", "file");

        var file = await FindAsync(id);
        Assert.Equal((ScanStatus.Pending, 0, null), (file.Scan, file.ScanAttempts, file.ScannedAt));
        using var download = await _client.GetAsync($"/api/v1/media/{id}/file", Ct);
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.True(download.Headers.CacheControl?.NoStore, $"Cache-Control: {download.Headers.CacheControl}");
    }

    [Fact]
    public async Task AnInfectedFileIsNeitherServedNorFoundByOtherModules()
    {
        var infected = await UploadAsync(FakeMalwareScanner.Eicar, "eicar.txt", "file");
        var image = await UploadAsync(SampleFiles.Png(500), "a.png", "image");
        await MarkAsync(infected, ScanVerdict.Infected(FakeMalwareScanner.EicarThreat));
        await MarkAsync(image, ScanVerdict.Infected(FakeMalwareScanner.EicarThreat));

        using var download = await _client.GetAsync($"/api/v1/media/{infected}/file", Ct);

        Assert.Equal(HttpStatusCode.NotFound, download.StatusCode);
        await using var scope = api.Services.CreateAsyncScope();
        var library = scope.ServiceProvider.GetRequiredService<IMediaLibrary>();
        Assert.Null(await library.FindAsync(infected, Ct));
        Assert.Null(await library.FindAsync(image, Ct));
        Assert.Empty(await library.ImageUrlsAsync([image], ImageVariant.ToWidth(640, ImageFormat.WebP), Ct));
        Assert.Empty(await library.ImagePreviewsAsync([image], Ct));
    }

    [Fact]
    public async Task ACleanFileIsCachedForAYear()
    {
        var id = await UploadAsync(SampleFiles.Pdf(500), "a.pdf", "file");
        await MarkAsync(id, ScanVerdict.Clean);

        using var download = await _client.GetAsync($"/api/v1/media/{id}/file", Ct);

        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal(TimeSpan.FromDays(365), download.Headers.CacheControl?.MaxAge);
        await using var scope = api.Services.CreateAsyncScope();
        Assert.NotNull(await scope.ServiceProvider.GetRequiredService<IMediaLibrary>().FindAsync(id, Ct));
    }

    [Fact]
    public async Task APhotoIsStoredWithoutItsLocationButWithItsOrientation()
    {
        var jpeg = ExifSamples.Jpeg(ExifSamples.Tiff(), withXmp: true);

        using var response = await PostAsync(jpeg, "photo.jpg");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        var file = await FindAsync(body.GetProperty("id").GetGuid());
        await using var original = (await api.Storage.OpenReadAsync(file.StorageKey, Ct))!;
        using var copy = new MemoryStream();
        await original.CopyToAsync(copy, Ct);
        var stored = copy.ToArray();
        Assert.True(stored.Length < jpeg.Length, "the XMP packet is left out");
        Assert.Equal((long)stored.Length, body.GetProperty("size").GetInt64());
        Assert.Equal((long)stored.Length, file.Size);
        var tiff = ExifSamples.TiffAfter(stored, "Exif\0\0"u8)!;
        Assert.Equal(ExifSamples.Tiff().AsSpan(0, ExifSamples.GpsStart).ToArray(), tiff.AsSpan(0, ExifSamples.GpsStart).ToArray());
        Assert.All(tiff.AsSpan(ExifSamples.GpsStart).ToArray(), b => Assert.Equal(0, b));
        using var codec = SKCodec.Create(new SKMemoryStream(stored));
        Assert.Equal(SKEncodedOrigin.RightTop, codec.EncodedOrigin);
        Assert.NotNull(body.GetProperty("preview").GetProperty("color").GetString());
    }

    private async Task MarkAsync(Guid id, ScanVerdict verdict)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MediaDbContext>();
        var file = await db.Files.SingleAsync(f => f.Id == id, Ct);
        file.StartScan();
        file.Scanned(verdict, api.Time.GetUtcNow());
        await db.SaveChangesAsync(Ct);
    }

    private async Task<MediaFile> FindAsync(Guid id)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<MediaDbContext>().Files.AsNoTracking().SingleAsync(f => f.Id == id, Ct);
    }

    private async Task<Guid> UploadAsync(byte[] bytes, string fileName, string kind)
    {
        using var response = await PostAsync(bytes, fileName);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(kind, body.GetProperty("kind").GetString());
        return body.GetProperty("id").GetGuid();
    }

    private async Task<HttpResponseMessage> PostAsync(byte[] bytes, string fileName)
    {
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = MediaTypeHeaderValue.Parse("application/octet-stream");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/media")
        {
            Content = new MultipartFormDataContent { { file, "file", fileName } },
        };
        request.As(Guid.CreateVersion7(api.Time.GetUtcNow()).ToString("D"));
        return await _client.SendAsync(request, Ct);
    }
}
