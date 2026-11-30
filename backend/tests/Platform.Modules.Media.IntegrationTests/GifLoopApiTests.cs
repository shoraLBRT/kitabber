using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Media.Loops;
using Platform.Modules.Media.Storage;
using Platform.Modules.Media.Uploads;
using Platform.Testing.Api;

namespace Platform.Modules.Media.IntegrationTests;

/// <summary>
/// E06-08 (ADR-0164): an uploaded animated GIF is queued for its looping video with its record, a still one stays an
/// image, and the videos of a ready loop are served to anyone in byte ranges.
/// </summary>
public sealed class GifLoopApiTests(MediaApi api) : IClassFixture<MediaApi>, IAsyncLifetime
{
    private static readonly DateTimeOffset _at = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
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
    public async Task AnUploadedAnimatedGifIsQueuedForItsLoopingVideo()
    {
        var jobs = new TaskCompletionSource<ConvertGifToVideo>(TaskCreationOptions.RunContinuationsAsynchronously);
        var endpoint = api.Services.GetRequiredService<IBus>().ConnectReceiveEndpoint(
            "test-convert-gif-" + Guid.NewGuid().ToString("N"),
            e => e.Handler<ConvertGifToVideo>(context =>
            {
                jobs.TrySetResult(context.Message);
                return Task.CompletedTask;
            }));
        await endpoint.Ready.WaitAsync(Ct);

        using var response = await UploadAsync(SampleFiles.AnimatedGif(frames: 3), "loop.gif");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        var id = body.GetProperty("id").GetGuid();
        Assert.Equal(("image", JsonValueKind.Null), (body.GetProperty("kind").GetString(), body.GetProperty("video").ValueKind));
        await using var scope = api.Services.CreateAsyncScope();
        var row = await scope.ServiceProvider.GetRequiredService<MediaDbContext>().Loops.AsNoTracking()
            .SingleAsync(l => l.FileId == id, Ct);
        Assert.Equal(LoopStatus.Pending, row.Status);
        var job = await jobs.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.Equal(id, job.MediaId);
        await endpoint.StopAsync(Ct);
    }

    [Theory]
    [InlineData("one-frame")]
    [InlineData("padded")]
    [InlineData("png")]
    public async Task AStillPictureGetsNoLoopingVideo(string sample)
    {
        var bytes = sample switch
        {
            "one-frame" => SampleFiles.AnimatedGif(frames: 1),
            "padded" => SampleFiles.Gif(500),
            _ => SampleFiles.Png(500),
        };

        using var response = await UploadAsync(bytes, sample == "png" ? "a.png" : "a.gif");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        await using var scope = api.Services.CreateAsyncScope();
        Assert.False(await scope.ServiceProvider.GetRequiredService<MediaDbContext>().Loops.AnyAsync(Ct));
    }

    [Fact]
    public async Task TheVideosOfAReadyLoopAreServedToAnyoneInRangesAndCachedForAYear()
    {
        const string Folder = "loops/0123456789abcdef0123456789abcdef";
        var mp4 = Enumerable.Range(0, 100).Select(i => (byte)i).ToArray();
        var id = await SeedAsync(loop => loop.Complete(Folder, mp4.Length, null, _at));
        using (var content = new MemoryStream(mp4))
        {
            await api.Storage.PutAsync(Folder + "/loop.mp4", content, "video/mp4", Ct);
        }

        using var whole = await _client.GetAsync($"/api/v1/media/{id}/loop/loop.mp4", Ct);
        using var range = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/media/{id}/loop/loop.mp4");
        range.Headers.Range = new RangeHeaderValue(10, 19);
        using var part = await _client.SendAsync(range, Ct);
        using var webm = await _client.GetAsync($"/api/v1/media/{id}/loop/loop.webm", Ct);
        using var other = await _client.GetAsync($"/api/v1/media/{id}/loop/poster.jpg", Ct);

        Assert.Equal(HttpStatusCode.OK, whole.StatusCode);
        Assert.Equal("video/mp4", whole.Content.Headers.ContentType?.MediaType);
        Assert.Equal(mp4, await whole.Content.ReadAsByteArrayAsync(Ct));
        Assert.Contains("immutable", whole.Headers.CacheControl?.ToString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.PartialContent, part.StatusCode);
        Assert.Equal(mp4[10..20], await part.Content.ReadAsByteArrayAsync(Ct));
        Assert.Equal(HttpStatusCode.NotFound, webm.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
    }

    [Fact]
    public async Task ALoopThatIsNotReadyServesNothing()
    {
        var id = await SeedAsync(_ => { });

        using var response = await _client.GetAsync($"/api/v1/media/{id}/loop/loop.mp4", Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private async Task<Guid> SeedAsync(Action<MediaLoop> change)
    {
        var file = MediaFile.Create(Guid.NewGuid(), FileFormats.Gif, 1000, StorageKeys.NewOriginal(), "loop.gif", _at);
        var loop = MediaLoop.Queue(file.Id, _at);
        loop.Start(_at);
        change(loop);
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MediaDbContext>();
        db.Files.Add(file);
        db.Loops.Add(loop);
        await db.SaveChangesAsync(Ct);
        return file.Id;
    }

    private async Task<HttpResponseMessage> UploadAsync(byte[] bytes, string fileName)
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
