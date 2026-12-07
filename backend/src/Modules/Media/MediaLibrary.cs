using Microsoft.EntityFrameworkCore;
using Platform.Modules.Media.Contracts;
using Platform.Modules.Media.ImageChecks;
using Platform.Modules.Media.Images;
using Platform.Modules.Media.Loops;
using Platform.Modules.Media.Scanning;
using Platform.Modules.Media.Uploads;

namespace Platform.Modules.Media;

/// <summary>
/// <see cref="IMediaLibrary"/> over the schema <c>media</c> (ADR-0034, ADR-0037, ADR-0040). A picture of a private message
/// is not in the library (ADR-0215): no content may name it and it has no public link, whoever asks.
/// </summary>
internal sealed class MediaLibrary(MediaDbContext db, ImgproxyUrls images) : IMediaLibrary
{
    public async Task<MediaFileSummary?> FindAsync(Guid mediaId, CancellationToken cancellationToken) =>
        await db.Files.AsNoTracking().SingleOrDefaultAsync(f => f.Id == mediaId && !f.IsPrivate && f.Scan != ScanStatus.Infected && f.ImageCheck != ImageCheckStatus.Rejected, cancellationToken) is { } file
            ? new MediaFileSummary(file.Id, file.OwnerAccountId, (MediaFileKind)(int)file.Kind, file.ContentType, file.FileName, file.Size)
            : null;

    public async Task<IReadOnlyDictionary<Guid, Uri>> ImageUrlsAsync(
        IReadOnlyCollection<Guid> mediaIds, ImageVariant variant, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(variant);
        var keys = await StorageKeysAsync(mediaIds, cancellationToken);
        return keys.ToDictionary(f => f.Key, f => images.Build(f.Value, variant));
    }

    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<ImageSource>>> ImageSourcesAsync(
        IReadOnlyCollection<Guid> mediaIds, IReadOnlyList<ImageVariant> variants, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(variants);
        var keys = await StorageKeysAsync(mediaIds, cancellationToken);
        return keys.ToDictionary(
            f => f.Key,
            f => (IReadOnlyList<ImageSource>)[.. variants.Select(v => new ImageSource(images.Build(f.Value, v), v.Width))]);
    }

    public async Task<IReadOnlyDictionary<Guid, ImagePreview>> ImagePreviewsAsync(
        IReadOnlyCollection<Guid> mediaIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(mediaIds);
        if (mediaIds.Count == 0)
        {
            return new Dictionary<Guid, ImagePreview>();
        }

        var ids = mediaIds.Distinct().ToList();
        var previews = await db.Files.AsNoTracking()
            .Where(f => ids.Contains(f.Id) && f.Kind == MediaKind.Image && !f.IsPrivate && f.Scan != ScanStatus.Infected && f.ImageCheck != ImageCheckStatus.Held && f.ImageCheck != ImageCheckStatus.Rejected && f.PreviewColor != null && f.PreviewImage != null)
            .Select(f => new { f.Id, f.PreviewColor, f.PreviewImage })
            .ToListAsync(cancellationToken);
        return previews.ToDictionary(f => f.Id, f => ImagePreview.FromWebP(f.PreviewColor!, f.PreviewImage!));
    }

    public async Task<IReadOnlyDictionary<Guid, ImageLoop>> ImageLoopsAsync(
        IReadOnlyCollection<Guid> mediaIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(mediaIds);
        if (mediaIds.Count == 0)
        {
            return new Dictionary<Guid, ImageLoop>();
        }

        var ids = mediaIds.Distinct().ToList();
        var loops = await db.Loops.AsNoTracking()
            .Where(l => ids.Contains(l.FileId) && l.Status == LoopStatus.Ready)
            .Where(l => !db.Files.Any(f => f.Id == l.FileId && (f.IsPrivate || f.ImageCheck == ImageCheckStatus.Held || f.ImageCheck == ImageCheckStatus.Rejected)))
            .Select(l => new { l.FileId, HasWebm = l.WebmSize != null })
            .ToListAsync(cancellationToken);
        return loops.ToDictionary(
            l => l.FileId,
            l => new ImageLoop(
                LoopEndpoints.FileUrl(l.FileId, GifVideoJob.Mp4FileName),
                l.HasWebm ? LoopEndpoints.FileUrl(l.FileId, GifVideoJob.WebmFileName) : null));
    }

    // The storage keys of the images among the identifiers: one query for a whole feed.
    private async Task<Dictionary<Guid, string>> StorageKeysAsync(
        IReadOnlyCollection<Guid> mediaIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(mediaIds);
        if (mediaIds.Count == 0)
        {
            return [];
        }

        var ids = mediaIds.Distinct().ToList();
        return await db.Files.AsNoTracking()
            .Where(f => ids.Contains(f.Id) && f.Kind == MediaKind.Image && !f.IsPrivate && f.Scan != ScanStatus.Infected && f.ImageCheck != ImageCheckStatus.Held && f.ImageCheck != ImageCheckStatus.Rejected)
            .ToDictionaryAsync(f => f.Id, f => f.StorageKey, cancellationToken);
    }
}
