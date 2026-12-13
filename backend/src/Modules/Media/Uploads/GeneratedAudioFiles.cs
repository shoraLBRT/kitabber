using Microsoft.EntityFrameworkCore;
using Platform.Modules.Media.Contracts;
using Platform.Modules.Media.Scanning;
using Platform.Modules.Media.Storage;

namespace Platform.Modules.Media.Uploads;

/// <summary>
/// The audio the platform makes itself (E17-12, ADR-0272): checked like an upload (<see cref="UploadRules"/>: an audio
/// format by content, at most <c>Media:MaxBytes:Audio</c>), put into the storage under a new random key and recorded for
/// its owner. The bytes come from the platform's own provider, not from a person, so the file is recorded as checked and
/// no antivirus job is queued — which also keeps this usable outside a consumer, where the workers have no outbox of
/// this module.
/// </summary>
public sealed class GeneratedAudioFiles(MediaDbContext db, IObjectStorage storage, MediaLimits limits, TimeProvider time)
    : IGeneratedAudio
{
    public async Task<GeneratedAudio> StoreAsync(Guid ownerAccountId, byte[] content, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        var header = content.AsSpan(0, Math.Min(content.Length, FileFormats.HeaderLength));
        var check = UploadRules.Check(null, header, content.Length, limits);
        if (check.Format is { } format && format.Kind != MediaKind.Audio)
        {
            return new GeneratedAudio(null, GeneratedAudioRefusal.UnsupportedType);
        }

        if (!check.Accepted)
        {
            return new GeneratedAudio(
                null,
                check.Refusal is UploadRefusal.UnsupportedType ? GeneratedAudioRefusal.UnsupportedType : GeneratedAudioRefusal.TooLarge);
        }

        var key = StorageKeys.NewOriginal();
        await using (var stream = new MemoryStream(content, writable: false))
        {
            await storage.PutAsync(key, stream, check.Format!.ContentType, cancellationToken);
        }

        var now = time.GetUtcNow();
        var file = MediaFile.Create(ownerAccountId, check.Format, content.Length, key, null, now);
        file.Scanned(ScanVerdict.Clean, now);
        db.Files.Add(file);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch
        {
            await storage.DeleteAsync(key, CancellationToken.None);
            throw;
        }

        return new GeneratedAudio(
            new MediaFileSummary(file.Id, file.OwnerAccountId, MediaFileKind.Audio, file.ContentType, null, file.Size), null);
    }

    public async Task DeleteAsync(Guid mediaId, CancellationToken cancellationToken)
    {
        var file = await db.Files.SingleOrDefaultAsync(f => f.Id == mediaId && f.Kind == MediaKind.Audio, cancellationToken);
        if (file is null)
        {
            return;
        }

        // The object first: a row left behind is tried again, an object left behind would never be found.
        await storage.DeleteAsync(file.StorageKey, cancellationToken);
        db.Files.Remove(file);
        await db.SaveChangesAsync(cancellationToken);
    }
}
