using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Platform.Configuration;
using Platform.Modules.Media.Storage;
using Platform.Modules.Media.Uploads;
using Platform.Modules.Media.Videos;
using Platform.Realtime;
using Platform.Testing.Containers;
using Platform.Testing.Hosting;
using Platform.Testing.Realtime;
using Platform.Workers;

namespace Platform.Modules.Media.IntegrationTests;

/// <summary>
/// E06-06 (ADR-0135): the real workers host (<see cref="WorkerHost.CreateBuilder"/>, in-memory bus and storage, the
/// fake transcoder) transcodes an uploaded video into several qualities and a poster, tells the owner's pages the
/// progress, retries a failure that may pass, and after the last attempt marks the video failed and tells the owner.
/// </summary>
public sealed class VideoProcessingTests(PostgresFixture postgres) : IAsyncLifetime
{
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(30);
    private static readonly DateTimeOffset _at = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
    private readonly RecordingPublisher _realtime = new();
    private IHost _host = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private FakeVideoTranscoder Transcoder => _host.Services.GetRequiredService<FakeVideoTranscoder>();

    private InMemoryObjectStorage Storage => _host.Services.GetRequiredService<InMemoryObjectStorage>();

    public async ValueTask InitializeAsync()
    {
        var database = await postgres.CreateDatabaseAsync();
        var builder = WorkerHost.CreateBuilder(
            ["--environment", PlatformEnvironments.Test, "--Messaging:Transport", "InMemory", "--Cache:Provider", "InMemory",
                "--Media:Storage:Provider", "InMemory", "--Media:Video:Transcoder", "Fake", "--Media:Video:MaxDurationSeconds", "60",
                "--Mail:Provider", "InMemory", $"--ConnectionStrings:Platform={database}"]);
        builder.Services.AddSingleton<IRealtimePublisher>(_realtime);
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
    public async Task AnUploadedVideoBecomesAvailableInSeveralQualitiesWithAPoster()
    {
        var owner = Guid.NewGuid();
        Transcoder.Probe = new VideoProbe(1920, 1080, TimeSpan.FromSeconds(42));
        var id = await UploadAsync(owner);

        var video = await FinishedAsync(id);

        Assert.Equal((VideoStatus.Ready, 100, 1, null), (video.Status, video.Progress, video.Attempts, video.Failure));
        Assert.Equal(["360p", "720p", "1080p"], video.Qualities);
        Assert.Equal((1920, 1080, 42_000), (video.Width, video.Height, video.DurationMs));
        Assert.Matches("^videos/[0-9a-f]{32}$", video.OutputKey);
        var files = Storage.Keys.Where(k => k.StartsWith(video.OutputKey + "/", StringComparison.Ordinal))
            .Select(k => k[(video.OutputKey!.Length + 1)..]).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(
            ["1080p.m3u8", "1080p_000.ts", "360p.m3u8", "360p_000.ts", "720p.m3u8", "720p_000.ts", "master.m3u8", "poster.jpg"],
            files);
        await using var master = (await Storage.OpenReadAsync(video.OutputKey + "/master.m3u8", Ct))!;
        using var reader = new StreamReader(master);
        var playlist = await reader.ReadToEndAsync(Ct);
        Assert.Contains("360p.m3u8", playlist, StringComparison.Ordinal);
        Assert.Contains("1080p.m3u8", playlist, StringComparison.Ordinal);
        Assert.Equal("application/vnd.apple.mpegurl", (await Storage.FindAsync(video.OutputKey + "/master.m3u8", Ct))!.ContentType);
    }

    [Fact]
    public async Task TheOwnersPagesSeeTheProgressUntilTheVideoIsReady()
    {
        var owner = Guid.NewGuid();
        var id = await UploadAsync(owner);

        await FinishedAsync(id);

        var states = StatesOf(owner, id);
        Assert.Equal("processing", states[0].Status);
        Assert.Equal(0, states[0].Progress);
        var progress = states.Where(s => s.Status == "processing").Select(s => s.Progress).ToList();
        Assert.True(progress.Count >= 3, $"only {progress.Count} progress events");
        Assert.Equal(progress.Order(), progress);
        Assert.Contains(progress, p => p is > 0 and < 100);
        var last = states[^1];
        Assert.Equal(("ready", 100), (last.Status, last.Progress));
        Assert.Equal($"/api/v1/media/{id}/video/master.m3u8", last.PlaylistUrl);
        Assert.DoesNotContain(_realtime.Published, e => e.Topic != RealtimeTopic.Account(owner));
    }

    [Fact]
    public async Task AFailureThatPassesIsRetried()
    {
        Transcoder.FailuresLeft = TranscodeVideoConsumer.MaxAttempts - 1;
        var id = await UploadAsync(Guid.NewGuid());

        var video = await FinishedAsync(id);

        Assert.Equal((VideoStatus.Ready, TranscodeVideoConsumer.MaxAttempts), (video.Status, video.Attempts));
    }

    [Fact]
    public async Task AfterTheLastAttemptTheVideoIsFailedAndTheOwnerIsTold()
    {
        var owner = Guid.NewGuid();
        Transcoder.FailuresLeft = 100;
        var id = await UploadAsync(owner);

        var video = await FinishedAsync(id);

        Assert.Equal((VideoStatus.Failed, MediaVideo.ProcessingFailure, TranscodeVideoConsumer.MaxAttempts),
            (video.Status, video.Failure, video.Attempts));
        Assert.Null(video.OutputKey);
        Assert.DoesNotContain(Storage.Keys, k => k.StartsWith(StorageKeys.VideosPrefix, StringComparison.Ordinal));
        var last = StatesOf(owner, id)[^1];
        Assert.Equal(("failed", "video_processing_failed"), (last.Status, last.Failure));
    }

    [Fact]
    public async Task AnUnreadableSourceFailsAtOnce()
    {
        Transcoder.Unreadable = true;
        var id = await UploadAsync(Guid.NewGuid());

        var video = await FinishedAsync(id);

        Assert.Equal((VideoStatus.Failed, MediaVideo.UnreadableFailure, 1), (video.Status, video.Failure, video.Attempts));
    }

    [Fact]
    public async Task AVideoLongerThanTheLimitFailsAtOnce()
    {
        Transcoder.Probe = new VideoProbe(1280, 720, TimeSpan.FromSeconds(61));
        var id = await UploadAsync(Guid.NewGuid());

        var video = await FinishedAsync(id);

        Assert.Equal((VideoStatus.Failed, MediaVideo.TooLongFailure, 1), (video.Status, video.Failure, video.Attempts));
        Assert.Equal(0, Transcoder.Runs);
    }

    [Fact]
    public async Task ARepeatedJobOfAFinishedVideoDoesNothing()
    {
        var id = await UploadAsync(Guid.NewGuid());
        var first = await FinishedAsync(id);
        _realtime.Clear();

        await _host.Services.GetRequiredService<IBus>().Publish(new TranscodeVideo(id), Ct);
        await Task.Delay(500, Ct);

        var again = await ReadAsync(id);
        Assert.Equal((first.OutputKey, 1), (again.OutputKey, again.Attempts));
        Assert.Empty(_realtime.Published);
    }

    // What the upload leaves for the worker: the original in the storage, the file's and the video's records and the job.
    private async Task<Guid> UploadAsync(Guid owner)
    {
        var key = StorageKeys.NewOriginal();
        using (var original = new MemoryStream(SampleFiles.Mp4(1000)))
        {
            await Storage.PutAsync(key, original, FileFormats.Mp4.ContentType, Ct);
        }

        var file = MediaFile.Create(owner, FileFormats.Mp4, 1000, key, "clip.mp4", _at);
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MediaDbContext>();
            db.Files.Add(file);
            db.Videos.Add(MediaVideo.Queue(file.Id, owner, _at));
            await db.SaveChangesAsync(Ct);
        }

        await _host.Services.GetRequiredService<IBus>().Publish(new TranscodeVideo(file.Id), Ct);
        return file.Id;
    }

    // The end of the processing is its last event: the consumer saves the finished video first and publishes after that,
    // so a test that waited for the record alone could look at the events before the last one was there (#546).
    private async Task<MediaVideo> FinishedAsync(Guid id)
    {
        await _realtime.WaitForAsync(
            e => e.Type == TranscodeVideoConsumer.EventType && e.Data is VideoState { Status: "ready" or "failed" } state && state.MediaId == id,
            _timeout,
            Ct);
        return await ReadAsync(id);
    }

    private async Task<MediaVideo> ReadAsync(Guid id)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<MediaDbContext>().Videos.AsNoTracking().SingleAsync(v => v.FileId == id, Ct);
    }

    private List<VideoState> StatesOf(Guid owner, Guid id) =>
        [.. _realtime.Published
            .Where(e => e.Topic == RealtimeTopic.Account(owner) && e.Type == TranscodeVideoConsumer.EventType)
            .Select(e => Assert.IsType<VideoState>(e.Data))
            .Where(s => s.MediaId == id)];
}
