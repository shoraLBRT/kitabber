using Microsoft.EntityFrameworkCore;
using Platform.Modules.Media.Contracts;
using Platform.Modules.Media.ImageChecks;
using Platform.Modules.Media.Scanning;
using Platform.Modules.Media.Storage;

namespace Platform.Modules.Media.Images;

/// <summary><see cref="IPrivateImages"/> over the schema <c>media</c> and the object storage (E13-04, ADR-0215).</summary>
internal sealed class PrivateImages(MediaDbContext db, IObjectStorage storage) : IPrivateImages
{
    public async Task<IReadOnlyDictionary<Guid, PrivateImage>> FindAsync(
        IReadOnlyCollection<Guid> mediaIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(mediaIds);
        if (mediaIds.Count == 0)
        {
            return new Dictionary<Guid, PrivateImage>();
        }

        var ids = mediaIds.Distinct().ToList();
        var files = await db.Files.AsNoTracking().Where(f => ids.Contains(f.Id) && f.IsPrivate).ToListAsync(cancellationToken);
        return files.ToDictionary(f => f.Id, View);
    }

    public async Task<PrivateImageContent?> OpenAsync(Guid mediaId, CancellationToken cancellationToken)
    {
        var file = await db.Files.AsNoTracking()
            .SingleOrDefaultAsync(f => f.Id == mediaId && f.IsPrivate, cancellationToken);
        return file is null || StateOf(file) != PrivateImageState.Shown
            ? null
            : new PrivateImageContent(new StoredObjectStream(storage, file.StorageKey, file.Size), file.ContentType);
    }

    private static PrivateImageState StateOf(MediaFile file) =>
        file.Scan == ScanStatus.Infected || file.ImageCheck == ImageCheckStatus.Rejected ? PrivateImageState.Removed
        : file.ImageCheck == ImageCheckStatus.Held ? PrivateImageState.Held
        : PrivateImageState.Shown;

    private static PrivateImage View(MediaFile file)
    {
        var state = StateOf(file);
        var preview = state == PrivateImageState.Shown && file is { PreviewColor: { } color, PreviewImage: { } image }
            ? ImagePreview.FromWebP(color, image)
            : null;
        return new PrivateImage(file.Id, file.OwnerAccountId, file.Width ?? 1, file.Height ?? 1, state, preview);
    }
}
