using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Platform.Modules.Media.Attachments;
using Platform.Testing.Api;

namespace Platform.Modules.Media.IntegrationTests;

/// <summary>
/// E05-18 (ADR-0158): an uploaded audio file is served to the player in byte ranges; an attached document passes the
/// type and size checks and downloads under its original name, never opened by the browser.
/// </summary>
public sealed class AttachmentApiTests(MediaApi api) : IClassFixture<MediaApi>, IAsyncLifetime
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
    public async Task AudioIsServedToAnyoneInByteRanges()
    {
        var bytes = SampleFiles.Mp3(4000);
        var id = await UploadAsync(bytes, "интервью.mp3", "audio");

        using var whole = await _client.GetAsync($"/api/v1/media/{id}/audio", Ct);
        Assert.Equal(HttpStatusCode.OK, whole.StatusCode);
        Assert.Equal("audio/mpeg", whole.Content.Headers.ContentType?.MediaType);
        Assert.Equal("bytes", string.Join(",", whole.Headers.AcceptRanges));
        Assert.Equal("nosniff", whole.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Null(whole.Content.Headers.ContentDisposition);
        Assert.Equal(bytes, await whole.Content.ReadAsByteArrayAsync(Ct));

        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/media/{id}/audio");
        request.Headers.Range = new RangeHeaderValue(1000, 1999);
        using var part = await _client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.PartialContent, part.StatusCode);
        Assert.Equal(bytes[1000..2000], await part.Content.ReadAsByteArrayAsync(Ct));
        Assert.Equal(4000, part.Content.Headers.ContentRange?.Length);
    }

    [Fact]
    public async Task FileDownloadsUnderItsOriginalName()
    {
        var bytes = SampleFiles.Pdf(3000);
        var id = await UploadAsync(bytes, @"C:\Документы\Статья «полностью».pdf", "file");

        using var response = await _client.GetAsync($"/api/v1/media/{id}/file", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var disposition = response.Content.Headers.ContentDisposition!;
        Assert.Equal("attachment", disposition.DispositionType);
        Assert.Equal("Статья «полностью».pdf", disposition.FileNameStar);
        Assert.Contains("filename*=UTF-8''", response.Content.Headers.GetValues("Content-Disposition").Single(), StringComparison.Ordinal);
        Assert.Equal("application/pdf", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal(AttachmentEndpoints.DownloadPolicy, response.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal(bytes, await response.Content.ReadAsByteArrayAsync(Ct));
    }

    [Fact]
    public async Task OfficeDocumentIsTakenByItsContainerAndName()
    {
        using var response = await PostAsync(SampleFiles.Zip(500), "План.docx");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("file", body.GetProperty("kind").GetString());
        Assert.Equal(
            "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            body.GetProperty("contentType").GetString());
        Assert.Equal("План.docx", body.GetProperty("fileName").GetString());
    }

    [Theory]
    [InlineData("setup.exe", nameof(SampleFiles.Executable), HttpStatusCode.UnsupportedMediaType, "media_type_unsupported")]
    [InlineData("page.html", nameof(SampleFiles.Html), HttpStatusCode.UnsupportedMediaType, "media_type_unsupported")]
    [InlineData("tool.jar", nameof(SampleFiles.Zip), HttpStatusCode.UnsupportedMediaType, "media_extension_mismatch")]
    public async Task ProgramOrPageIsRefused(string name, string sample, HttpStatusCode status, string code)
    {
        var bytes = (byte[])typeof(SampleFiles).GetMethod(sample)!.Invoke(null, [256])!;

        using var response = await PostAsync(bytes, name);

        Assert.Equal(status, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(code, body.GetProperty("code").GetString());
    }

    [Fact]
    public async Task FileLargerThanItsLimitIsRefused()
    {
        using var response = await PostAsync(SampleFiles.Pdf(MediaApi.FileLimit + 1), "big.pdf");

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public async Task EachAddressServesOnlyItsKind()
    {
        var audio = await UploadAsync(SampleFiles.Ogg(500), "voice.ogg", "audio");
        var file = await UploadAsync(SampleFiles.Pdf(500), "a.pdf", "file");
        var image = await UploadAsync(SampleFiles.Png(500), "a.png", "image");

        foreach (var path in new[]
        {
            $"/api/v1/media/{file}/audio", $"/api/v1/media/{image}/audio", $"/api/v1/media/{audio}/file",
            $"/api/v1/media/{image}/file", $"/api/v1/media/{Guid.CreateVersion7()}/file",
        })
        {
            using var response = await _client.GetAsync(path, Ct);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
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
        request.As(Guid.NewGuid().ToString("D"));
        return await _client.SendAsync(request, Ct);
    }
}
