using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Platform.Configuration;
using Platform.Modules.Media.Loops;
using Platform.Modules.Media.Storage;
using Platform.Modules.Media.Uploads;
using Platform.Testing.Containers;
using Platform.Testing.Hosting;
using Platform.Workers;

namespace Platform.Modules.Media.IntegrationTests;

/// <summary>
/// E06-08 (ADR-0164): the real workers host (<see cref="WorkerHost.CreateBuilder"/>, in-memory bus and storage, the
/// fake converter) turns an uploaded animated GIF into a muted MP4 and WebM smaller than the GIF, keeps the GIF an image
/// when it is over the limits or the video is no smaller, retries a failure that may pass and gives up after the last.
/// </summary>
public sealed class GifLoopProcessingTests(PostgresFixture postgres) : IAsyncLifetime
{
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(30);
    private static readonly DateTimeOffset _at = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
    private IHost _host = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private FakeGifToVideo Converter => _host.Services.GetRequiredService<FakeGifToVideo>();

    private InMemoryObjectStorage Storage => _host.Services.GetRequiredService<InMemoryObjectStorage>();

    public async ValueTask InitializeAsync()
    {
        var database = await postgres.CreateDatabaseAsync();
        var builder = WorkerHost.CreateBuilder(
            ["--environment", PlatformEnvironments.Test, "--Messaging:Transport", "InMemory", "--Cache:Provider", "InMemory",
                "--Media:Storage:Provider", "InMemory", "--Media:Video:Transcoder", "Fake", "--Media:GifVideo:MaxFrames", "100",
                "--Media:GifVideo:MaxDurationSeconds", "8", "--Mail:Provider", "InMemory", $"--ConnectionStrings:Platform={database}"]);
        _host = builder.Build();
        await HostStartGate.RunAsync(async () =>
        {
            await using (var scope = _host.Services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<MediaDbContext>().Database.MigrateAsync(Ct);
            }

            await _host.StartAsync(Ct);
        }, Ct);
    }

    public async ValueTask DisposeAsync()
    {
        await _host.StopAsync(CancellationToken.None);
        _host.Dispose();
    }

    [Fact]
    public async Task AnAnimatedGifBecomesALoopingMp4AndWebmSmallerThanTheGif()
    {
        var gif = SampleFiles.AnimatedGif(frames: 30, delay: 5);
        var id = await UploadAsync(gif);

        var loop = await FinishedAsync(id);

        Assert.Equal((LoopStatus.Ready, 1, null), (loop.Status, loop.Attempts, loop.Failure));
        Assert.Equal((30, 1500), (loop.Frames, loop.DurationMs));
        Assert.Matches("^loops/[0-9a-f]{32}$", loop.OutputKey);
        Assert.True(loop.Mp4Size < gif.Length, $"the MP4 of {loop.Mp4Size} bytes is not smaller than the GIF of {gif.Length}");
        Assert.True(loop.WebmSize < gif.Length);
        var mp4 = (await Storage.FindAsync(loop.OutputKey + "/loop.mp4", Ct))!;
        var webm = (await Storage.FindAsync(loop.OutputKey + "/loop.webm", Ct))!;
        Assert.Equal(("video/mp4", "video/webm"), (mp4.ContentType, webm.ContentType));
        Assert.Equal((loop.Mp4Size, loop.WebmSize), (mp4.Size, webm.Size));
    }

    [Fact]
    public async Task AWebmNoSmallerThanTheGifIsLeftOut()
    {
        Converter.WebmShare = 1.5;
        var id = await UploadAsync(SampleFiles.AnimatedGif(frames: 10));

        var loop = await FinishedAsync(id);

        Assert.Equal(LoopStatus.Ready, loop.Status);
        Assert.Null(loop.WebmSize);
        Assert.Equal(["loop.mp4"], Storage.Keys.Where(k => k.StartsWith(loop.OutputKey + "/", StringComparison.Ordinal))
            .Select(k => k[(loop.OutputKey!.Length + 1)..]));
    }

    [Fact]
    public async Task AnMp4NoSmallerThanTheGifLeavesItAnImage()
    {
        Converter.Mp4Share = 1;
        var id = await UploadAsync(SampleFiles.AnimatedGif(frames: 10));

        var loop = await FinishedAsync(id);

        Assert.Equal((LoopStatus.Failed, MediaLoop.NotSmallerFailure, null), (loop.Status, loop.Failure, loop.OutputKey));
        Assert.DoesNotContain(Storage.Keys, k => k.StartsWith(StorageKeys.LoopsPrefix, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(101, 2)]
    [InlineData(50, 20)]
    public async Task AGifOverTheLimitsStaysAnImageWithoutAConversion(int frames, int delay)
    {
        var id = await UploadAsync(SampleFiles.AnimatedGif(frames, delay));

        var loop = await FinishedAsync(id);

        Assert.Equal((LoopStatus.Failed, MediaLoop.TooLongFailure, 1), (loop.Status, loop.Failure, loop.Attempts));
        Assert.Equal(0, Converter.Runs);
    }

    [Fact]
    public async Task AFailureThatPassesIsRetried()
    {
        Converter.FailuresLeft = ConvertGifToVideoConsumer.MaxAttempts - 1;
        var id = await UploadAsync(SampleFiles.AnimatedGif(frames: 10));

        var loop = await FinishedAsync(id);

        Assert.Equal((LoopStatus.Ready, ConvertGifToVideoConsumer.MaxAttempts), (loop.Status, loop.Attempts));
    }

    [Fact]
    public async Task AfterTheLastAttemptTheGifStaysAnImage()
    {
        Converter.FailuresLeft = 100;
        var id = await UploadAsync(SampleFiles.AnimatedGif(frames: 10));

        var loop = await FinishedAsync(id);

        Assert.Equal((LoopStatus.Failed, MediaLoop.ProcessingFailure, ConvertGifToVideoConsumer.MaxAttempts),
            (loop.Status, loop.Failure, loop.Attempts));
    }

    [Fact]
    public async Task AnUnreadableGifFailsAtOnce()
    {
        Converter.Unreadable = true;
        var id = await UploadAsync(SampleFiles.AnimatedGif(frames: 10));

        var loop = await FinishedAsync(id);

        Assert.Equal((LoopStatus.Failed, MediaLoop.UnreadableFailure, 1), (loop.Status, loop.Failure, loop.Attempts));
    }

    [Fact]
    public async Task ARepeatedJobOfAFinishedLoopDoesNothing()
    {
        var id = await UploadAsync(SampleFiles.AnimatedGif(frames: 10));
        var first = await FinishedAsync(id);

        await _host.Services.GetRequiredService<IBus>().Publish(new ConvertGifToVideo(id), Ct);
        await Task.Delay(500, Ct);

        var again = await FinishedAsync(id);
        Assert.Equal((first.OutputKey, 1, 1), (again.OutputKey, again.Attempts, Converter.Runs));
    }

    // What the upload leaves for the worker: the GIF in the storage, the file's and the loop's records and the job.
    private async Task<Guid> UploadAsync(byte[] gif)
    {
        var key = StorageKeys.NewOriginal();
        using (var original = new MemoryStream(gif))
        {
            await Storage.PutAsync(key, original, FileFormats.Gif.ContentType, Ct);
        }

        var file = MediaFile.Create(Guid.NewGuid(), FileFormats.Gif, gif.Length, key, "loop.gif", _at);
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MediaDbContext>();
            db.Files.Add(file);
            db.Loops.Add(MediaLoop.Queue(file.Id, _at));
            await db.SaveChangesAsync(Ct);
        }

        await _host.Services.GetRequiredService<IBus>().Publish(new ConvertGifToVideo(file.Id), Ct);
        return file.Id;
    }

    private async Task<MediaLoop> FinishedAsync(Guid id)
    {
        var deadline = DateTime.UtcNow + _timeout;
        while (true)
        {
            await using (var scope = _host.Services.CreateAsyncScope())
            {
                var loop = await scope.ServiceProvider.GetRequiredService<MediaDbContext>().Loops.AsNoTracking()
                    .SingleAsync(l => l.FileId == id, Ct);
                if (loop.IsFinished)
                {
                    return loop;
                }
            }

            Assert.True(DateTime.UtcNow < deadline, $"the loop of {id} was not finished in {_timeout.TotalSeconds:0}s");
            await Task.Delay(100, Ct);
        }
    }
}
