using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Platform.Modules.Media.Contracts;
using Platform.Modules.Media.Images;
using Platform.Modules.Media.Storage;
using Platform.Modules.Media.Uploads;

namespace Platform.Modules.Media.ImageChecks;

/// <summary><see cref="IMediaModeration"/> over the schema <c>media</c> (E15-19, ADR-0187).</summary>
internal sealed partial class MediaModeration(
    MediaDbContext db,
    IObjectStorage storage,
    TimeProvider time,
    ILogger<MediaModeration> logger) : IMediaModeration
{
    /// <summary>The longer side of the copy the moderator sees, in pixels.</summary>
    public const int ReviewSide = 800;

    private const int _reviewQuality = 75;

    public async Task<string?> ReviewImageAsync(Guid mediaId, CancellationToken cancellationToken)
    {
        var key = await db.Files.AsNoTracking()
            .Where(f => f.Id == mediaId && f.Kind == MediaKind.Image && f.ImageCheck != ImageCheckStatus.Rejected)
            .Select(f => f.StorageKey)
            .SingleOrDefaultAsync(cancellationToken);
        if (key is null)
        {
            return null;
        }

        await using var original = await storage.OpenReadAsync(key, cancellationToken);
        if (original is null)
        {
            return null;
        }

        // Skia reads the stream by seeking: the original is copied once, it is at most Media:MaxBytes:Image.
        using var copy = new MemoryStream();
        await original.CopyToAsync(copy, cancellationToken);
        copy.Position = 0;
        var webp = ImagePreviews.Render(copy, ReviewSide, _reviewQuality);
        return webp is null ? null : "data:image/webp;base64," + Convert.ToBase64String(webp);
    }

    public Task ApproveImageAsync(Guid mediaId, CancellationToken cancellationToken) =>
        DecideAsync(mediaId, approved: true, cancellationToken);

    public Task RejectImageAsync(Guid mediaId, CancellationToken cancellationToken) =>
        DecideAsync(mediaId, approved: false, cancellationToken);

    private async Task DecideAsync(Guid mediaId, bool approved, CancellationToken ct)
    {
        var file = await db.Files.SingleOrDefaultAsync(f => f.Id == mediaId, ct);
        if (file is null || !file.ImageReviewed(approved, time.GetUtcNow()))
        {
            return;
        }

        await db.SaveChangesAsync(ct);
        if (!approved)
        {
            try
            {
                await storage.DeleteAsync(file.StorageKey, CancellationToken.None);
            }
#pragma warning disable CA1031 // The image is already rejected and never served by the API; a leftover object is only logged.
            catch (Exception e)
#pragma warning restore CA1031
            {
                LogNotRemoved(logger, e, file.StorageKey);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The original {StorageKey} of a rejected image could not be removed")]
    private static partial void LogNotRemoved(ILogger logger, Exception exception, string storageKey);
}
