using Microsoft.Extensions.Logging;
using Platform.Messaging;
using Platform.Modules.Media.ImageChecks;
using Platform.Modules.Media.Images;
using Platform.Modules.Media.Loops;
using Platform.Modules.Media.Scanning;
using Platform.Modules.Media.Storage;
using Platform.Modules.Media.Videos;

namespace Platform.Modules.Media.Uploads;

/// <summary>The result of <see cref="MediaUploads.UploadAsync"/>: the saved file, or the check that refused it.</summary>
public sealed record UploadResult(MediaFile? File, UploadCheck Check, MediaVideo? Video = null);

/// <summary>
/// Accepting an upload (ADR-0030): check it by <see cref="UploadRules"/>, put the original into the storage under a new
/// random key, then record it with its owner; an image
/// gets its blurred preview and dominant colour first (ADR-0067). When the record cannot be saved, the object is removed again.
/// </summary>
public sealed partial class MediaUploads(
    MediaDbContext db,
    IObjectStorage storage,
    IModuleOutbox<MediaDbContext> outbox,
    MediaLimits limits,
    TimeProvider time,
    ILogger<MediaUploads> logger)
{
    /// <summary>The longer side a picture of a private message is stored with, in pixels (ADR-0215).</summary>
    public const int PrivateSide = 1920;

    private const int _privateQuality = 82;

    /// <summary>
    /// Uploads <paramref name="content"/> (a readable, seekable stream of <paramref name="size"/> bytes) for
    /// <paramref name="ownerAccountId"/>.
    /// </summary>
    public async Task<UploadResult> UploadAsync(
        Guid ownerAccountId, string? fileName, Stream content, long size, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        var header = new byte[FileFormats.HeaderLength];
        var read = await content.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, cancellationToken);
        var check = UploadRules.Check(fileName, header.AsSpan(0, read), size, limits);
        if (!check.Accepted)
        {
            return new UploadResult(null, check);
        }

        // A photo loses where it was taken before anything is stored (ADR-0182); the size is then the cleaned one.
        await using var scrubbed = check.Format!.Kind == MediaKind.Image ? await ScrubAsync(content, cancellationToken) : null;
        if (scrubbed is not null)
        {
            content = scrubbed;
            size = scrubbed.Length;
        }

        return await StoreAsync(ownerAccountId, fileName, content, size, check, null, cancellationToken);
    }

    /// <summary>
    /// Uploads a picture of a private message (E13-04, ADR-0215) for <paramref name="ownerAccountId"/>: the same checks of
    /// the content and the size, but only an image Skia can read. What is stored is not the uploaded file but an upright
    /// WebP of at most <see cref="PrivateSide"/> pixels on its longer side, without any of the file's metadata; an animated
    /// GIF, which has no EXIF, is stored as it is. The file is marked private (<see cref="MediaFile.IsPrivate"/>).
    /// </summary>
    public async Task<UploadResult> UploadPrivateImageAsync(
        Guid ownerAccountId, string? fileName, Stream content, long size, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        var header = new byte[FileFormats.HeaderLength];
        var read = await content.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, cancellationToken);
        var check = UploadRules.Check(fileName, header.AsSpan(0, read), size, limits);
        if (check.Format is { } format && format.Kind != MediaKind.Image)
        {
            check = new UploadCheck(null, UploadRefusal.UnsupportedType);
        }

        if (!check.Accepted)
        {
            return new UploadResult(null, check);
        }

        if (check.Format == FileFormats.Gif && IsAnimated(content))
        {
            content.Position = 0;
            return ImagePreviews.SizeOf(content) is { } frame
                ? await StoreAsync(ownerAccountId, null, content, size, check, frame, cancellationToken)
                : Unreadable();
        }

        if (Render(content) is not { } picture)
        {
            return Unreadable();
        }

        await using var webp = new MemoryStream(picture.WebP, writable: false);
        return await StoreAsync(
            ownerAccountId,
            null,
            webp,
            webp.Length,
            check with { Format = FileFormats.WebP },
            (picture.Width, picture.Height),
            cancellationToken);

        static UploadResult Unreadable() => new(null, new UploadCheck(null, UploadRefusal.UnsupportedType));
    }

    private async Task<UploadResult> StoreAsync(
        Guid ownerAccountId,
        string? fileName,
        Stream content,
        long size,
        UploadCheck check,
        (int Width, int Height)? privateSize,
        CancellationToken cancellationToken)
    {
        var preview = check.Format!.Kind == MediaKind.Image ? Preview(content) : null;
        content.Position = 0;
        var key = StorageKeys.NewOriginal();
        await storage.PutAsync(key, content, check.Format.ContentType, cancellationToken);
        var file = MediaFile.Create(ownerAccountId, check.Format, size, key, fileName, time.GetUtcNow(), preview, privateSize);
        db.Files.Add(file);

        // The antivirus checks every upload in the workers (ADR-0182): the request does not wait for it.
        await outbox.Publish(new ScanMediaFile(file.Id), cancellationToken);
        if (file.ImageCheck == ImageCheckStatus.Pending)
        {
            // An image is also checked for explicit content (ADR-0187); it is shown meanwhile.
            await outbox.Publish(new CheckImage(file.Id), cancellationToken);
        }

        MediaVideo? video = null;
        if (file.Kind == MediaKind.Video)
        {
            // Transcoding is queued with the record (ADR-0135): the job leaves the outbox only once the file is saved.
            video = MediaVideo.Queue(file.Id, ownerAccountId, file.CreatedAt);
            db.Videos.Add(video);
            await outbox.Publish(new TranscodeVideo(file.Id), cancellationToken);
        }
        else if (!file.IsPrivate && file.ContentType == FileFormats.Gif.ContentType && IsAnimated(content))
        {
            // The loop is public, so a picture of a private message gets none (ADR-0215).
            // An animated GIF gets its looping video the same way (ADR-0164); a single frame stays an image.
            db.Loops.Add(MediaLoop.Queue(file.Id, file.CreatedAt));
            await outbox.Publish(new ConvertGifToVideo(file.Id), cancellationToken);
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch
        {
            await RemoveOrphanAsync(key);
            throw;
        }

        return new UploadResult(file, check, video);
    }

    // The image without its location in a new stream, or null when it had none; an image is at most Media:MaxBytes:Image.
    private static async Task<MemoryStream?> ScrubAsync(Stream content, CancellationToken cancellationToken)
    {
        content.Position = 0;
        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, cancellationToken);
        return LocationScrubber.Scrub(buffer.GetBuffer().AsSpan(0, (int)buffer.Length)) is { } cleaned
            ? new MemoryStream(cleaned, writable: false)
            : null;
    }

    // The picture a private message keeps; null when Skia cannot read the upload.
    private RenderedImage? Render(Stream content)
    {
        content.Position = 0;
        try
        {
            return ImagePreviews.RenderSized(content, PrivateSide, _privateQuality);
        }
#pragma warning disable CA1031 // A picture the decoder fails on is refused, like any content that is not an image.
        catch (Exception e)
#pragma warning restore CA1031
        {
            LogPreviewFailed(logger, e);
            return null;
        }
    }

    // Two frames tell an animation; the worker reads the whole GIF for its limits (ADR-0164).
    private static bool IsAnimated(Stream content)
    {
        content.Position = 0;
        return GifAnimation.Read(content, stopAfterFrames: 2)?.IsAnimated == true;
    }

    // The blurred preview and the dominant colour (ADR-0067); an image Skia cannot read is kept without them.
    private ImagePreviewData? Preview(Stream content)
    {
        content.Position = 0;
        try
        {
            var preview = ImagePreviews.Compute(content);
            if (preview is null)
            {
                LogNoPreview(logger);
            }

            return preview;
        }
#pragma warning disable CA1031 // A preview is an extra: a decoder failure never refuses an accepted upload.
        catch (Exception e)
#pragma warning restore CA1031
        {
            LogPreviewFailed(logger, e);
            return null;
        }
    }

    private async Task RemoveOrphanAsync(string key)
    {
        try
        {
            await storage.DeleteAsync(key, CancellationToken.None);
        }
#pragma warning disable CA1031 // The original failure is the one to report; a leftover object is only logged.
        catch (Exception e)
#pragma warning restore CA1031
        {
            LogOrphan(logger, e, key);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "An uploaded image could not be decoded for its preview")]
    private static partial void LogNoPreview(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The preview of an uploaded image failed")]
    private static partial void LogPreviewFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The original {StorageKey} was stored but not recorded and could not be removed")]
    private static partial void LogOrphan(ILogger logger, Exception exception, string storageKey);
}
