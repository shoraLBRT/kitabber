using Microsoft.EntityFrameworkCore;
using Platform.Modules.Media.Contracts;
using Platform.Modules.Media.Uploads;

namespace Platform.Modules.Media.Telegram;

/// <summary>The rules of the Telegram copies (E19-06, ADR-0240) and the query of <see cref="ITelegramMediaCopies"/>.</summary>
public sealed class TelegramMediaCopies(MediaDbContext db) : ITelegramMediaCopies
{
    /// <summary>How long an upload address of a command works: the command may wait in the queue while the gateway is away.</summary>
    public static readonly TimeSpan UploadUrlLifetime = TimeSpan.FromDays(2);

    /// <summary>Commands to the gateway whose address expired before the file was put, before the copy gives up.</summary>
    public const int MaxRequests = 3;

    /// <summary>
    /// The limit of a file of this kind: the limit of the upload it will be. A document may be anything, so it gets the
    /// largest one; the upload checks it again by its content.
    /// </summary>
    public static long LimitOf(string kind, MediaLimits limits)
    {
        ArgumentNullException.ThrowIfNull(limits);
        return kind switch
        {
            "photo" => limits.Image,
            "video" or "animation" or "video_note" => limits.Video,
            "audio" or "voice" => limits.Audio,
            "document" => limits.Largest,
            _ => limits.File,
        };
    }

    public async Task<IReadOnlyList<TelegramMediaCopy>> FindAsync(
        Guid ownerAccountId, IReadOnlyCollection<string> fileUniqueIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(fileUniqueIds);
        var copies = await db.TelegramCopies.AsNoTracking()
            .Where(c => c.OwnerAccountId == ownerAccountId && fileUniqueIds.Contains(c.FileUniqueId))
            .ToListAsync(cancellationToken);
        return [.. copies.Select(c => c.State())];
    }
}
