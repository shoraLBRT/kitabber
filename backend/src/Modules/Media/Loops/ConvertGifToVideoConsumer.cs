using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Platform.Modules.Media.Storage;
using Platform.Modules.Media.Videos;

namespace Platform.Modules.Media.Loops;

/// <summary>
/// An animated GIF was uploaded and waits for its looping video (E06-08, ADR-0164). The upload publishes it through the
/// Media module's outbox with the file's record. Internal to the module.
/// </summary>
/// <param name="MediaId">The GIF's media file.</param>
public sealed record ConvertGifToVideo(Guid MediaId);

/// <summary>The limits of the conversion of GIFs (E06-08, ADR-0164).</summary>
/// <param name="MaxFrames">The most frames; a GIF with more stays an image (<c>gif_too_long</c>).</param>
/// <param name="MaxDuration">The longest pass of the animation; a longer GIF stays an image.</param>
public sealed record GifVideoSettings(int MaxFrames, TimeSpan MaxDuration)
{
    public const int DefaultMaxFrames = 3000;

    /// <summary>Two minutes.</summary>
    public const int DefaultMaxDurationSeconds = 120;
}

/// <summary>
/// Converts an uploaded animated GIF in the workers host (E06-08, ADR-0164): downloads it, reads its frames and their
/// delays, checks the limits, makes the videos with <see cref="IGifToVideo"/> and keeps each one only if it is smaller
/// than the GIF — the MP4 is required, the WebM optional — under a new folder of the storage, then marks the loop
/// ready. A GIF that cannot be read, is over the limits or gives no smaller MP4 stays an image at once; any other
/// failure is retried by the bus, and the <see cref="MaxAttempts"/>-th one gives up. A repeated message of a finished
/// loop does nothing.
/// </summary>
public sealed partial class ConvertGifToVideoConsumer(
    MediaDbContext db,
    IObjectStorage storage,
    IGifToVideo converter,
    GifVideoSettings settings,
    TimeProvider time,
    ILogger<ConvertGifToVideoConsumer> logger) : IConsumer<ConvertGifToVideo>
{
    /// <summary>The attempts before a GIF is left an image; the bus retries three times in memory (Platform.Messaging).</summary>
    public const int MaxAttempts = 3;

    public async Task Consume(ConsumeContext<ConvertGifToVideo> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var ct = context.CancellationToken;
        var id = context.Message.MediaId;
        var loop = await db.Loops.SingleOrDefaultAsync(l => l.FileId == id, ct);
        var file = await db.Files.AsNoTracking().SingleOrDefaultAsync(f => f.Id == id, ct);
        if (loop is null || file is null || loop.IsFinished)
        {
            return;
        }

        loop.Start(time.GetUtcNow());
        await db.SaveChangesAsync(ct);
        var work = Directory.CreateTempSubdirectory("gif-");
        var uploaded = new List<string>();
        try
        {
            await ConvertAsync(loop, file, work.FullName, uploaded, ct);
        }
        catch (UnreadableVideoException e)
        {
            LogUnreadable(logger, e, id);
            await RemoveAsync(uploaded);
            await FailAsync(id, MediaLoop.UnreadableFailure, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            await RemoveAsync(uploaded);
            db.ChangeTracker.Clear();
            var current = await db.Loops.SingleAsync(l => l.FileId == id, ct);
            if (current.Attempts < MaxAttempts)
            {
                LogRetried(logger, e, id, current.Attempts);
                throw;
            }

            LogFailed(logger, e, id, current.Attempts);
            await FailAsync(id, MediaLoop.ProcessingFailure, ct);
        }
        finally
        {
            TryDelete(work);
        }
    }

    private async Task ConvertAsync(MediaLoop loop, MediaFile file, string work, List<string> uploaded, CancellationToken ct)
    {
        var source = Path.Combine(work, "source.gif");
        await using (var original = await storage.OpenReadAsync(file.StorageKey, ct)
            ?? throw new UnreadableVideoException("The original is missing from the storage."))
        await using (var copy = File.Create(source))
        {
            await original.CopyToAsync(copy, ct);
        }

        GifInfo? gif;
        await using (var read = File.OpenRead(source))
        {
            gif = GifAnimation.Read(read);
        }

        if (gif is null || !gif.IsAnimated)
        {
            throw new UnreadableVideoException("The original is not an animated GIF.");
        }

        loop.Describe(gif);
        if (gif.Frames > settings.MaxFrames || gif.Duration > settings.MaxDuration)
        {
            loop.Fail(MediaLoop.TooLongFailure, time.GetUtcNow());
            await db.SaveChangesAsync(ct);
            return;
        }

        var output = Directory.CreateDirectory(Path.Combine(work, "out")).FullName;
        await converter.ConvertAsync(new GifVideoJob(source, output, gif), ct);
        var gifSize = new FileInfo(source).Length;
        var mp4 = new FileInfo(Path.Combine(output, GifVideoJob.Mp4FileName));
        if (!mp4.Exists)
        {
            throw new InvalidOperationException("The converter wrote no MP4.");
        }

        // The video replaces the GIF only to make it lighter (ADR-0164): one no smaller is not worth keeping.
        if (mp4.Length >= gifSize)
        {
            loop.Fail(MediaLoop.NotSmallerFailure, time.GetUtcNow());
            await db.SaveChangesAsync(ct);
            return;
        }

        var webm = new FileInfo(Path.Combine(output, GifVideoJob.WebmFileName));
        var keepWebm = webm.Exists && webm.Length < gifSize;
        var folder = StorageKeys.NewLoop();
        await PutAsync(folder, mp4, uploaded, ct);
        if (keepWebm)
        {
            await PutAsync(folder, webm, uploaded, ct);
        }

        loop.Complete(folder, mp4.Length, keepWebm ? webm.Length : null, time.GetUtcNow());
        await db.SaveChangesAsync(ct);
    }

    private async Task PutAsync(string folder, FileInfo file, List<string> uploaded, CancellationToken ct)
    {
        var key = folder + "/" + file.Name;
        await using var content = file.OpenRead();
        await storage.PutAsync(key, content, GifVideoJob.ContentTypeOf(file.Name), ct);
        uploaded.Add(key);
    }

    private async Task FailAsync(Guid id, string failure, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var loop = await db.Loops.SingleAsync(l => l.FileId == id, ct);
        if (loop.IsFinished)
        {
            return;
        }

        loop.Fail(failure, time.GetUtcNow());
        await db.SaveChangesAsync(ct);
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "The GIF {MediaId} cannot be read and stays an image")]
    private static partial void LogUnreadable(ILogger logger, Exception exception, Guid mediaId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Attempt {Attempt} at the GIF {MediaId} failed; the bus retries it")]
    private static partial void LogRetried(ILogger logger, Exception exception, Guid mediaId, int attempt);

    [LoggerMessage(Level = LogLevel.Error, Message = "The GIF {MediaId} failed {Attempts} times and stays an image")]
    private static partial void LogFailed(ILogger logger, Exception exception, Guid mediaId, int attempts);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The video {StorageKey} of a GIF could not be removed after a failure")]
    private static partial void LogOrphan(ILogger logger, Exception exception, string storageKey);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The work folder {Path} of a GIF could not be removed")]
    private static partial void LogWorkLeft(ILogger logger, Exception exception, string path);
}

/// <summary>One GIF at a time per workers instance, like the videos: encoding takes the processor.</summary>
public sealed class ConvertGifToVideoConsumerDefinition : ConsumerDefinition<ConvertGifToVideoConsumer>
{
    public ConvertGifToVideoConsumerDefinition() => ConcurrentMessageLimit = 1;
}
