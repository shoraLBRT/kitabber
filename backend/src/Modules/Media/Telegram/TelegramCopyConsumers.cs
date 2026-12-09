using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Platform.Messaging;
using Platform.Modules.Media.Contracts;
using Platform.Modules.Media.Storage;
using Platform.Modules.Media.Uploads;
using Platform.Telegram.Contracts;

namespace Platform.Modules.Media.Telegram;

/// <summary>
/// Asks the gateway for the files of <see cref="CopyTelegramMedia"/> (ADR-0240). A file whose known size passes the limit
/// of its kind is refused at once; a finished copy tells its end again; a pending one is asked again only when its upload
/// address has expired. Each command carries a signed address of a new key in the inbox and leaves with the record,
/// through the consumer's outbox.
/// </summary>
public sealed class CopyTelegramMediaConsumer(
    MediaDbContext db, IObjectStorage storage, ITelegramGateway gateway, MediaLimits limits, TimeProvider time)
    : IConsumer<CopyTelegramMedia>
{
    public async Task Consume(ConsumeContext<CopyTelegramMedia> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var ct = context.CancellationToken;
        var owner = context.Message.OwnerAccountId;
        var files = context.Message.Files
            .Where(f => f.FileUniqueId.Length is > 0 and <= TelegramFileCopy.FileUniqueIdMaxLength
                && f.FileId.Length is > 0 and <= TelegramFileCopy.FileIdMaxLength)
            .DistinctBy(f => f.FileUniqueId, StringComparer.Ordinal)
            .ToList();
        var ids = files.Select(f => f.FileUniqueId).ToList();
        var known = await db.TelegramCopies
            .Where(c => c.OwnerAccountId == owner && ids.Contains(c.FileUniqueId))
            .ToDictionaryAsync(c => c.FileUniqueId, StringComparer.Ordinal, ct);
        var now = time.GetUtcNow();
        foreach (var file in files)
        {
            if (known.TryGetValue(file.FileUniqueId, out var copy))
            {
                if (copy.Finished)
                {
                    await context.Publish(copy.FinishedEvent(), ct);
                    continue;
                }

                if (copy.RequestExpiresAt > now)
                {
                    continue;
                }
            }
            else
            {
                copy = TelegramFileCopy.Create(owner, file, StorageKeys.NewTelegramInbox(), now);
                db.TelegramCopies.Add(copy);
            }

            var limit = TelegramMediaCopies.LimitOf(copy.Kind, limits);
            if (file.Size > limit)
            {
                copy.Refuse(TelegramMediaFailure.TooLarge, now);
                await context.Publish(copy.FinishedEvent(), ct);
                continue;
            }

            await RequestAsync(copy, file.FileId, limit, storage, gateway, now, ct);
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>Sends a new command for the copy.</summary>
    internal static async Task RequestAsync(
        TelegramFileCopy copy,
        string fileId,
        long limit,
        IObjectStorage storage,
        ITelegramGateway gateway,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var expiresAt = now + TelegramMediaCopies.UploadUrlLifetime;
        var requestId = copy.Request(fileId, expiresAt);
        var url = await storage.GetUploadUrlAsync(copy.InboxKey, expiresAt, ct);
        await gateway.CopyFileAsync(new CopyTelegramFile(requestId, fileId, limit, url, expiresAt), ct);
    }
}

/// <summary>The inbox of the Media schema for <see cref="CopyTelegramMediaConsumer"/> (ADR-0005).</summary>
public sealed class CopyTelegramMediaConsumerDefinition : ModuleConsumerDefinition<CopyTelegramMediaConsumer, MediaDbContext>;

/// <summary>
/// The gateway put a file into the inbox (ADR-0240): it goes into the owner's library through
/// <see cref="MediaUploads"/>, exactly like a file sent from the device — the checks of type and size, the removal of
/// the location, the antivirus, the check of images, the transcoding (ADR-0003, п. 6). The inbox object is then removed.
/// An answer to an older command, or a repeated one, does nothing.
/// </summary>
public sealed partial class TelegramFileCopiedConsumer(
    MediaDbContext db,
    IObjectStorage storage,
    MediaUploads uploads,
    TimeProvider time,
    ILogger<TelegramFileCopiedConsumer> logger) : IConsumer<TelegramFileCopied>
{
    public async Task Consume(ConsumeContext<TelegramFileCopied> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var ct = context.CancellationToken;
        var copy = await db.TelegramCopies.SingleOrDefaultAsync(c => c.RequestId == context.Message.CopyId, ct);
        if (copy is null || copy.Finished)
        {
            return;
        }

        await using (var inbox = await storage.OpenReadAsync(copy.InboxKey, ct))
        {
            if (inbox is null)
            {
                LogMissing(logger, copy.Id);
                copy.Refuse(TelegramMediaFailure.Unavailable, time.GetUtcNow());
            }
            else
            {
                // The upload reads the file more than once, so it goes through a file of its own.
                await using var local = new FileStream(
                    Path.GetTempFileName(), FileMode.Create, FileAccess.ReadWrite, FileShare.None, 81920,
                    FileOptions.Asynchronous | FileOptions.DeleteOnClose);
                await inbox.CopyToAsync(local, ct);
                local.Position = 0;
                var result = await uploads.UploadAsync(copy.OwnerAccountId, copy.FileName, local, local.Length, ct);
                if (result.File is { } file)
                {
                    copy.Store(file.Id, file.Size, time.GetUtcNow());
                }
                else
                {
                    copy.Refuse(
                        result.Check.Refusal == UploadRefusal.TooLarge ? TelegramMediaFailure.TooLarge : TelegramMediaFailure.UnsupportedType,
                        time.GetUtcNow());
                }
            }
        }

        await context.Publish(copy.FinishedEvent(), ct);
        await db.SaveChangesAsync(ct);
        await storage.DeleteAsync(copy.InboxKey, ct);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The Telegram copy {CopyId} has no file in the inbox")]
    private static partial void LogMissing(ILogger logger, Guid copyId);
}

/// <summary>The inbox of the Media schema for <see cref="TelegramFileCopiedConsumer"/> (ADR-0005).</summary>
public sealed class TelegramFileCopiedConsumerDefinition : ModuleConsumerDefinition<TelegramFileCopiedConsumer, MediaDbContext>;

/// <summary>
/// The gateway did not copy a file (ADR-0240). An expired upload address is given anew up to
/// <see cref="TelegramMediaCopies.MaxRequests"/> commands; otherwise the copy is refused, and the post names the file with
/// a link to the original (ADR-0239).
/// </summary>
public sealed class TelegramFileNotCopiedConsumer(
    MediaDbContext db, IObjectStorage storage, ITelegramGateway gateway, MediaLimits limits, TimeProvider time)
    : IConsumer<TelegramFileNotCopied>
{
    public async Task Consume(ConsumeContext<TelegramFileNotCopied> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var ct = context.CancellationToken;
        var copy = await db.TelegramCopies.SingleOrDefaultAsync(c => c.RequestId == context.Message.CopyId, ct);
        if (copy is null || copy.Finished)
        {
            return;
        }

        var now = time.GetUtcNow();
        if (context.Message.Failure == TelegramFileFailure.Expired && copy.Requests < TelegramMediaCopies.MaxRequests)
        {
            await CopyTelegramMediaConsumer.RequestAsync(
                copy, copy.FileId, TelegramMediaCopies.LimitOf(copy.Kind, limits), storage, gateway, now, ct);
        }
        else
        {
            copy.Refuse(
                context.Message.Failure == TelegramFileFailure.TooLarge ? TelegramMediaFailure.TooLarge : TelegramMediaFailure.Unavailable,
                now);
            await context.Publish(copy.FinishedEvent(), ct);
        }

        await db.SaveChangesAsync(ct);
    }
}

/// <summary>The inbox of the Media schema for <see cref="TelegramFileNotCopiedConsumer"/> (ADR-0005).</summary>
public sealed class TelegramFileNotCopiedConsumerDefinition : ModuleConsumerDefinition<TelegramFileNotCopiedConsumer, MediaDbContext>;
