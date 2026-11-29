using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Media.Storage;
using Platform.Modules.Media.Uploads;
using Platform.Modules.Media.Videos;
using Platform.Testing.Api;

namespace Platform.Modules.Media.IntegrationTests;

/// <summary>
/// E06-06 (ADR-0135): an uploaded video is queued for transcoding with its record, its owner reads its processing,
/// and the files of a ready video are served to anyone.
/// </summary>
public sealed class VideoApiTests(MediaApi api) : IClassFixture<MediaApi>, IAsyncLifetime
{
    private static readonly DateTimeOffset _at = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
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
    public async Task AnUploadedVideoIsQueuedForTranscodingWithItsRecord()
    {
        var owner = Guid.NewGuid();
        var jobs = new TaskCompletionSource<TranscodeVideo>(TaskCreationOptions.RunContinuationsAsynchronously);
        var endpoint = api.Services.GetRequiredService<IBus>().ConnectReceiveEndpoint(
            "test-transcode-video-" + Guid.NewGuid().ToString("N"),
            e => e.Handler<TranscodeVideo>(context =>
            {
                jobs.TrySetResult(context.Message);
                return Task.CompletedTask;
            }));
        await endpoint.Ready.WaitAsync(Ct);

        using var response = await UploadAsync(owner, SampleFiles.Mp4(2000), "clip.mp4");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        var id = body.GetProperty("id").GetGuid();
        var video = body.GetProperty("video");
        Assert.Equal(("pending", 0), (video.GetProperty("status").GetString(), video.GetProperty("progress").GetInt32()));
        Assert.Equal(JsonValueKind.Null, video.GetProperty("playlistUrl").ValueKind);
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MediaDbContext>();
        var row = await db.Videos.AsNoTracking().SingleAsync(v => v.FileId == id, Ct);
        Assert.Equal((owner, VideoStatus.Pending), (row.OwnerAccountId, row.Status));
        // The job is stored with the record and leaves the outbox for the workers (ADR-0005).
        var job = await jobs.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.Equal(id, job.MediaId);
        await endpoint.StopAsync(Ct);
    }

    [Fact]
    public async Task AnImageHasNoVideoProcessing()
    {
        using var response = await UploadAsync(Guid.NewGuid(), SampleFiles.Png(500), "a.png");

        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("video").ValueKind);
        await using var scope = api.Services.CreateAsyncScope();
        Assert.False(await scope.ServiceProvider.GetRequiredService<MediaDbContext>().Videos.AnyAsync(Ct));
    }

    [Fact]
    public async Task TheOwnerReadsTheProcessingAndNoOneElseSeesIt()
    {
        var owner = Guid.NewGuid();
        var id = await SeedAsync(owner, video => video.Report(37, _at));

        using var mine = await GetAsync($"/api/v1/media/{id}/video", owner);
        using var others = await GetAsync($"/api/v1/media/{id}/video", Guid.NewGuid());
        using var guest = await GetAsync($"/api/v1/media/{id}/video", null);

        Assert.Equal(HttpStatusCode.OK, mine.StatusCode);
        var state = await mine.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(("processing", 37), (state.GetProperty("status").GetString(), state.GetProperty("progress").GetInt32()));
        Assert.Equal(HttpStatusCode.NotFound, others.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, guest.StatusCode);
    }

    [Fact]
    public async Task TheFilesOfAReadyVideoAreServedToAnyoneAndCachedForAYear()
    {
        var id = await SeedAsync(Guid.NewGuid(), video => video.Complete("videos/0123456789abcdef0123456789abcdef", ["360p"], _at));
        await PutAsync("videos/0123456789abcdef0123456789abcdef/master.m3u8", "#EXTM3U\n360p.m3u8\n");

        using var master = await GetAsync($"/api/v1/media/{id}/video/master.m3u8", null);
        using var missing = await GetAsync($"/api/v1/media/{id}/video/720p.m3u8", null);
        using var outside = await GetAsync($"/api/v1/media/{id}/video/..%2Foriginals%2Fx.ts", null);

        Assert.Equal(HttpStatusCode.OK, master.StatusCode);
        Assert.Equal("application/vnd.apple.mpegurl", master.Content.Headers.ContentType?.MediaType);
        Assert.Equal("#EXTM3U\n360p.m3u8\n", await master.Content.ReadAsStringAsync(Ct));
        Assert.Contains("immutable", master.Headers.CacheControl?.ToString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, outside.StatusCode);
    }

    [Fact]
    public async Task AVideoThatIsNotReadyServesNoFiles()
    {
        var id = await SeedAsync(Guid.NewGuid(), _ => { });

        using var response = await GetAsync($"/api/v1/media/{id}/video/master.m3u8", null);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private async Task<Guid> SeedAsync(Guid owner, Action<MediaVideo> change)
    {
        var file = MediaFile.Create(owner, FileFormats.Mp4, 1000, StorageKeys.NewOriginal(), "clip.mp4", _at);
        var video = MediaVideo.Queue(file.Id, owner, _at);
        video.Start(_at);
        change(video);
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MediaDbContext>();
        db.Files.Add(file);
        db.Videos.Add(video);
        await db.SaveChangesAsync(Ct);
        return file.Id;
    }

    private async Task PutAsync(string key, string text)
    {
        using var content = new MemoryStream(Encoding.UTF8.GetBytes(text));
        await api.Storage.PutAsync(key, content, VideoLadder.ContentTypeOf(key), Ct);
    }

    private async Task<HttpResponseMessage> GetAsync(string path, Guid? account)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (account is { } id)
        {
            request.As(id.ToString("D"));
        }

        return await _client.SendAsync(request, Ct);
    }

    private async Task<HttpResponseMessage> UploadAsync(Guid account, byte[] bytes, string fileName)
    {
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = MediaTypeHeaderValue.Parse("application/octet-stream");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/media")
        {
            Content = new MultipartFormDataContent { { file, "file", fileName } },
        };
        request.As(account.ToString("D"));
        return await _client.SendAsync(request, Ct);
    }
}
