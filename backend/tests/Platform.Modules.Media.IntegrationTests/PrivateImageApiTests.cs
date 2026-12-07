using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Media.Contracts;
using Platform.Modules.Media.ImageChecks;
using Platform.Modules.Media.Scanning;
using Platform.Modules.Media.Uploads;
using Platform.Testing.Api;

namespace Platform.Modules.Media.IntegrationTests;

/// <summary>
/// E13-04 (ADR-0215): <c>POST /api/v1/media/private</c> takes only an image and stores a re-encoded copy without the
/// file's metadata and name; an animated GIF stays as it is and gets no public loop.
/// </summary>
public sealed class PrivateImageApiTests(MediaApi api) : IClassFixture<MediaApi>, IAsyncLifetime
{
    private const string _account = "0195f3a0-0000-7000-8000-000000000205";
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
    public async Task AnImageIsStoredReEncodedWithoutItsMetadataAndName()
    {
        var photo = ExifSamples.Jpeg(ExifSamples.Tiff());
        Assert.Contains("Exif", Encoding.Latin1.GetString(photo), StringComparison.Ordinal);
        using var response = await UploadAsync(photo, "Паспорт.jpg");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("image/webp", body.GetProperty("contentType").GetString());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("fileName").ValueKind);
        var file = await FindAsync(body.GetProperty("id").GetGuid());
        Assert.True(file.IsPrivate);
        Assert.Equal((ScanStatus.Pending, ImageCheckStatus.Pending), (file.Scan, file.ImageCheck));
        var stored = await StoredAsync(file);
        Assert.Equal(stored.Length, file.Size);
        Assert.DoesNotContain("Exif", Encoding.Latin1.GetString(stored), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(
            (body.GetProperty("width").GetInt32(), body.GetProperty("height").GetInt32()), Pictures.SizeOf(stored));
        Assert.Single(api.Storage.Keys);
    }

    [Fact]
    public async Task AnAnimatedGifStaysAnimatedAndGetsNoPublicLoop()
    {
        var gif = SampleFiles.AnimatedGif(3, width: 8, height: 6);
        using var response = await UploadAsync(gif, "a.gif");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        var file = await FindAsync(id);
        Assert.Equal(("image/gif", 8, 6), (file.ContentType, file.Width, file.Height));
        Assert.Equal(gif, await StoredAsync(file));
        await using var scope = api.Services.CreateAsyncScope();
        Assert.False(await scope.ServiceProvider.GetRequiredService<MediaDbContext>().Loops.AnyAsync(Ct));
        await using var opened = (await scope.ServiceProvider.GetRequiredService<IPrivateImages>().OpenAsync(id, Ct))!.Content;
        Assert.Equal(gif.Length, opened.Length);
    }

    [Fact]
    public async Task OnlyAReadableImageWithinTheLimitOfASignedInAccountIsTaken()
    {
        foreach (var (bytes, name, status) in new[]
                 {
                     (SampleFiles.Pdf(), "a.pdf", HttpStatusCode.UnsupportedMediaType),
                     (SampleFiles.Mp4(), "a.mp4", HttpStatusCode.UnsupportedMediaType),
                     (SampleFiles.Png(), "broken.png", HttpStatusCode.UnsupportedMediaType),
                     (SampleFiles.Png(MediaApi.ImageLimit + 1), "large.png", HttpStatusCode.RequestEntityTooLarge),
                     ([], "empty.png", HttpStatusCode.BadRequest),
                 })
        {
            using var refused = await UploadAsync(bytes, name);
            Assert.Equal(status, refused.StatusCode);
        }

        using var guest = await UploadAsync(Pictures.Png(10, 10), "a.png", signedIn: false);
        Assert.Equal(HttpStatusCode.Unauthorized, guest.StatusCode);
        Assert.Empty(api.Storage.Keys);
    }

    private async Task<HttpResponseMessage> UploadAsync(byte[] bytes, string name, bool signedIn = true)
    {
        using var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using var form = new MultipartFormDataContent { { file, "file", name } };
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/media/private") { Content = form };
        if (signedIn)
        {
            request.As(_account);
        }

        return await _client.SendAsync(request, Ct);
    }

    private async Task<MediaFile> FindAsync(Guid id)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<MediaDbContext>().Files.SingleAsync(f => f.Id == id, Ct);
    }

    private async Task<byte[]> StoredAsync(MediaFile file)
    {
        await using var stored = (await api.Storage.OpenReadAsync(file.StorageKey, Ct))!;
        using var copy = new MemoryStream();
        await stored.CopyToAsync(copy, Ct);
        return copy.ToArray();
    }
}
