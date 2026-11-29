using System.Text;
using System.Threading.Channels;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Platform.Modules.Media.Storage;
using Platform.Realtime;

namespace Platform.Modules.Media.Videos;

/// <summary>
/// A video was uploaded and waits for transcoding (E06-06, ADR-0135). The upload publishes it through the Media
/// module's outbox with the file's record, so it leaves only once the file is saved. Internal to the module.
/// </summary>
/// <param name="MediaId">The video's media file.</param>
public sealed record TranscodeVideo(Guid MediaId);

/// <summary>
/// Transcodes an uploaded video in the workers host (E06-06, ADR-0135): downloads the original, probes it, checks the
/// duration limit, makes the qualities of <see cref="VideoLadder"/> and the poster with <see cref="IVideoTranscoder"/>,
/// puts them with the master playlist under a new folder of the storage and marks the video ready. Each step and each
/// percent of progress is saved and sent to the owner's pages as <c>media.video</c> in <c>account:&lt;id&gt;</c>.
/// A source that cannot be read or is too long fails at once; any other failure is retried by the bus, and the
/// <see cref="MaxAttempts"/>-th one marks the video failed and tells the owner. A repeated message of a finished video
/// does nothing.
/// </summary>
public sealed partial class TranscodeVideoConsumer(
    MediaDbContext db,
    IObjectStorage storage,
    IVideoTranscoder transcoder,
    VideoSettings settings,
    IRealtimePublisher realtime,
    TimeProvider time,
    ILogger<TranscodeVideoConsumer> logger) : IConsumer<TranscodeVideo>
{
    /// <summary>The realtime event of a video's processing, in the owner's topic.</summary>
    public const string EventType = "media.video";

    /// <summary>
    /// The attempts before a video is given up. The bus retries a failed message three times in memory
    /// (Platform.Messaging), so it never runs out before this count.
    /// </summary>
    public const int MaxAttempts = 3;

    public async Task Consume(ConsumeContext<TranscodeVideo> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var ct = context.CancellationToken;
        var id = context.Message.MediaId;
        var video = await db.Videos.SingleOrDefaultAsync(v => v.FileId == id, ct);
        var file = await db.Files.AsNoTracking().SingleOrDefaultAsync(f => f.Id == id, ct);
        if (video is null || file is null || video.IsFinished)
        {
            return;
        }

        video.Start(time.GetUtcNow());
        await db.SaveChangesAsync(ct);
        await PublishAsync(video, ct);
        var work = Directory.CreateTempSubdirectory("video-");
        var uploaded = new List<string>();
        try
        {
            await TranscodeAsync(video, file, work.FullName, uploaded, ct);
        }
        catch (UnreadableVideoException e)
        {
            LogUnreadable(logger, e, id);
            await RemoveAsync(uploaded);
            await FailAsync(id, MediaVideo.UnreadableFailure, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            await RemoveAsync(uploaded);
            db.ChangeTracker.Clear();
            var current = await db.Videos.SingleAsync(v => v.FileId == id, ct);
            if (current.Attempts < MaxAttempts)
            {
                LogRetried(logger, e, id, current.Attempts);
                throw;
            }

            LogFailed(logger, e, id, current.Attempts);
            await FailAsync(id, MediaVideo.ProcessingFailure, ct);
        }
        finally
        {
            TryDelete(work);
        }
    }

    private async Task TranscodeAsync(MediaVideo video, MediaFile file, string work, List<string> uploaded, CancellationToken ct)
    {
        var source = Path.Combine(work, "source");
        await using (var original = await storage.OpenReadAsync(file.StorageKey, ct)
            ?? throw new UnreadableVideoException("The original is missing from the storage."))
        await using (var copy = File.Create(source))
        {
            await original.CopyToAsync(copy, ct);
        }

        var probe = await transcoder.ProbeAsync(source, ct);
        video.Describe(probe.Width, probe.Height, probe.Duration);
        if (probe.Duration > settings.MaxDuration)
        {
            video.Fail(MediaVideo.TooLongFailure, time.GetUtcNow());
            await db.SaveChangesAsync(ct);
            await PublishAsync(video, ct);
            return;
        }

        var qualities = VideoLadder.For(probe);
        var output = Directory.CreateDirectory(Path.Combine(work, "out")).FullName;
        await RunWithProgressAsync(video, new VideoJob(source, output, qualities, probe), ct);
        await File.WriteAllTextAsync(
            Path.Combine(output, VideoLadder.MasterFileName), VideoLadder.MasterPlaylist(qualities), Encoding.UTF8, ct);

        var folder = StorageKeys.NewVideo();
        foreach (var path in Directory.EnumerateFiles(output))
        {
            var name = Path.GetFileName(path);
            if (!VideoLadder.IsFileName(name))
            {
                continue;
            }

            var key = folder + "/" + name;
            await using var content = File.OpenRead(path);
            await storage.PutAsync(key, content, VideoLadder.ContentTypeOf(name), ct);
            uploaded.Add(key);
        }

        video.Complete(folder, qualities.Select(q => q.Name), time.GetUtcNow());
        await db.SaveChangesAsync(ct);
        await PublishAsync(video, ct);
    }

    // The transcoder reports from its own thread; the percents go through a channel to this one, which alone uses
    // the context: each percent that moves the progress on is saved and sent.
    private async Task RunWithProgressAsync(MediaVideo video, VideoJob job, CancellationToken ct)
    {
        var percents = Channel.CreateUnbounded<int>(new UnboundedChannelOptions { SingleReader = true });
        var progress = new ChannelProgress(percents.Writer);
        var transcoding = Task.Run(
            async () =>
            {
                try
                {
                    await transcoder.TranscodeAsync(job, progress, ct);
                }
                finally
                {
                    percents.Writer.Complete();
                }
            },
            ct);
        await foreach (var percent in percents.Reader.ReadAllAsync(ct))
        {
            if (video.Report(percent, time.GetUtcNow()))
            {
                await db.SaveChangesAsync(ct);
                await PublishAsync(video, ct);
            }
        }

        await transcoding;
    }

    private async Task FailAsync(Guid id, string failure, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var video = await db.Videos.SingleAsync(v => v.FileId == id, ct);
        if (video.IsFinished)
        {
            return;
        }

        video.Fail(failure, time.GetUtcNow());
        await db.SaveChangesAsync(ct);
        await PublishAsync(video, ct);
    }

    // The pages are told; a channel that cannot take it undoes nothing: the state is saved and read on the next request.
    private async Task PublishAsync(MediaVideo video, CancellationToken ct)
    {
        try
        {
            await realtime.PublishAsync(RealtimeTopic.Account(video.OwnerAccountId), EventType, VideoState.Of(video), ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            LogNotPublished(logger, e, video.FileId);
        }
    }

    private async Task RemoveAsync(List<string> keys)
    {
        foreach (var key in keys)
        {
            try
            {
                await storage.DeleteAsync(key, CancellationToken.None);
            }
#pragma warning disable CA1031 // The failure being handled is the one to report; a leftover object is only logged.
            catch (Exception e)
#pragma warning restore CA1031
            {
                LogOrphan(logger, e, key);
            }
        }

        keys.Clear();
    }

    private void TryDelete(DirectoryInfo work)
    {
        try
        {
            work.Delete(recursive: true);
        }
        catch (IOException e)
        {
            LogWorkLeft(logger, e, work.FullName);
        }
        catch (UnauthorizedAccessException e)
        {
            LogWorkLeft(logger, e, work.FullName);
        }
    }

    private sealed class ChannelProgress(ChannelWriter<int> writer) : IProgress<double>
    {
        public void Report(double value) => writer.TryWrite((int)Math.Floor(Math.Clamp(value, 0, 1) * 100));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The video {MediaId} cannot be read and is marked failed")]
    private static partial void LogUnreadable(ILogger logger, Exception exception, Guid mediaId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Attempt {Attempt} at the video {MediaId} failed; the bus retries it")]
    private static partial void LogRetried(ILogger logger, Exception exception, Guid mediaId, int attempt);

    [LoggerMessage(Level = LogLevel.Error, Message = "The video {MediaId} failed {Attempts} times and is marked failed")]
    private static partial void LogFailed(ILogger logger, Exception exception, Guid mediaId, int attempts);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The progress of the video {MediaId} was not sent to its owner's pages")]
    private static partial void LogNotPublished(ILogger logger, Exception exception, Guid mediaId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The transcoded file {StorageKey} could not be removed after a failure")]
    private static partial void LogOrphan(ILogger logger, Exception exception, string storageKey);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The work folder {Path} of a video could not be removed")]
    private static partial void LogWorkLeft(ILogger logger, Exception exception, string path);
}

/// <summary>
/// One video at a time per workers instance: transcoding takes the processor, so a second one would only slow both.
/// </summary>
public sealed class TranscodeVideoConsumerDefinition : ConsumerDefinition<TranscodeVideoConsumer>
{
    public TranscodeVideoConsumerDefinition() => ConcurrentMessageLimit = 1;
}
