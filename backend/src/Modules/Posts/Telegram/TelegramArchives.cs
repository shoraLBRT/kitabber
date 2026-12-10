using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Platform.Modules.Media.Contracts;
using Platform.Telegram.Contracts;
using Platform.Telegram.Conversion;

namespace Platform.Modules.Posts.Telegram;

/// <summary>
/// What an uploaded export may be (ADR-0253). The archive is untrusted: every limit counts the bytes really read, not the
/// sizes the archive declares.
/// </summary>
/// <param name="MaxBytes">The upload itself, and any one file unpacked from it.</param>
/// <param name="MaxJsonBytes"><c>result.json</c> unpacked.</param>
/// <param name="MaxEntries">Entries in the archive.</param>
/// <param name="MaxUnpackedBytes">All the files unpacked from it together: a zip bomb stops here.</param>
public sealed record TelegramArchiveLimits(long MaxBytes, long MaxJsonBytes, int MaxEntries, long MaxUnpackedBytes)
{
    public static TelegramArchiveLimits Default { get; } = new(1L << 30, 64L << 20, 50_000, 4L << 30);
}

/// <summary>Why an uploaded export starts no import.</summary>
public enum TelegramArchiveProblem
{
    /// <summary>Not a ZIP, no <c>result.json</c> in it, or that is not JSON.</summary>
    Invalid,

    /// <summary>The export of something else than one channel: a group, a person, a whole account.</summary>
    NotChannel,

    /// <summary>The export of another channel than the linked one.</summary>
    WrongChannel,

    /// <summary>Unpacked, it is larger than <see cref="TelegramArchiveLimits"/> allow.</summary>
    TooLarge,

    /// <summary>An import of the channel is running.</summary>
    Running,
}

/// <summary>The import an uploaded export started, or why it started none.</summary>
public sealed record TelegramArchiveStart(TelegramImport? Import, TelegramArchiveProblem? Problem);

/// <summary>
/// Starts an import from a Telegram Desktop export the author uploaded (E19-08, ADR-0253): the fallback that needs no
/// access of the platform to Telegram. The archive is read where the upload was buffered and is never written out by
/// the names of its entries: <c>result.json</c> becomes the messages of the gateway's contract
/// (<see cref="TelegramDesktopExport"/>), kept as <see cref="TelegramArchiveMessage"/> rows, and the files of the posts
/// to carry go one by one, through a temporary file of a random name, into the inbox of the copies
/// (<see cref="ITelegramArchiveFiles"/>). From there the import runs as one the gateway reads (ADR-0241): same converter,
/// same checks, same key «channel + message», so a repeated upload carries nothing twice.
/// </summary>
public sealed class TelegramArchives(PostsDbContext db, ITelegramArchiveFiles files, TelegramArchiveLimits limits, TimeProvider time)
{
    /// <summary>The name of the file Telegram Desktop writes the chat into, in JSON.</summary>
    public const string ResultFile = "result.json";

    private const int _copyBuffer = 81920;

    // The end of central directory record every zip ends with.
    private const int _endRecordLength = 22;

    public async Task<TelegramArchiveStart> StartAsync(
        Guid accountId, Guid blogId, string channel, Stream content, TelegramImportChoices choices, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(choices);
        if (await db.TelegramImports.AnyAsync(i => i.Channel == channel && i.Status == TelegramImportStatus.Running, ct))
        {
            return Refused(TelegramArchiveProblem.Running);
        }

        // Shorter than the end record of a zip: some buffered streams cannot even seek back to look for it.
        if (content.CanSeek && content.Length < _endRecordLength)
        {
            return Refused(TelegramArchiveProblem.Invalid);
        }

        try
        {
            using var archive = new ZipArchive(content, ZipArchiveMode.Read, leaveOpen: true);
            return await StartAsync(accountId, blogId, channel, archive, choices, ct);
        }
        catch (Exception error) when (error is InvalidDataException or EndOfStreamException or NotSupportedException)
        {
            return Refused(TelegramArchiveProblem.Invalid);
        }
    }

    private async Task<TelegramArchiveStart> StartAsync(
        Guid accountId, Guid blogId, string channel, ZipArchive archive, TelegramImportChoices choices, CancellationToken ct)
    {
        if (archive.Entries.Count > limits.MaxEntries)
        {
            return Refused(TelegramArchiveProblem.TooLarge);
        }

        // The export is a folder; the author zips the folder or its content, so result.json is at the root or one level in.
        var result = archive.Entries
            .Where(e => e.Name == ResultFile && e.FullName.Count(c => c == '/') <= 1 && TelegramDesktopExport.IsSafePath(e.FullName))
            .OrderBy(e => e.FullName.Length)
            .FirstOrDefault();
        if (result is null)
        {
            return Refused(TelegramArchiveProblem.Invalid);
        }

        var folder = result.FullName[..^ResultFile.Length];
        TelegramExport? export;
        using (var buffer = new MemoryStream())
        {
            if (!await CopyAsync(result, buffer, limits.MaxJsonBytes, ct))
            {
                return Refused(TelegramArchiveProblem.TooLarge);
            }

            buffer.Position = 0;
            try
            {
                using var json = await JsonDocument.ParseAsync(buffer, cancellationToken: ct);
                export = TelegramDesktopExport.Read(json.RootElement);
            }
            catch (JsonException)
            {
                return Refused(TelegramArchiveProblem.Invalid);
            }
        }

        if (export is null)
        {
            return Refused(TelegramArchiveProblem.NotChannel);
        }

        if (export.ChannelId.ToString(CultureInfo.InvariantCulture) != channel)
        {
            return Refused(TelegramArchiveProblem.WrongChannel);
        }

        var now = time.GetUtcNow();
        var import = TelegramImport.Start(accountId, blogId, channel, choices, now, TelegramImportSource.Archive);
        var wanted = choices.CopyMedia ? await FilesToCarryAsync(channel, export.Messages, choices, ct) : [];
        var budget = limits.MaxUnpackedBytes;
        var rows = new List<TelegramArchiveMessage>(export.Messages.Count);
        foreach (var message in export.Messages)
        {
            var kept = message;
            if (message.Media is { } media)
            {
                // Only the files of the posts to carry are unpacked; any other is named as missing.
                var fileId = ITelegramArchiveFiles.Scheme;
                var size = media.Size;
                if (wanted.Contains(media.FileUniqueId) && media.FileId.Length > 0
                    && archive.GetEntry(folder + media.FileId) is { } entry)
                {
                    await using var local = new FileStream(
                        Path.GetTempFileName(), FileMode.Create, FileAccess.ReadWrite, FileShare.None, _copyBuffer,
                        FileOptions.Asynchronous | FileOptions.DeleteOnClose);
                    var limit = Math.Min(limits.MaxBytes, budget);
                    if (await CopyAsync(entry, local, limit, ct))
                    {
                        budget -= local.Length;
                        size = local.Length;
                        local.Position = 0;
                        fileId = await files.KeepAsync(local, ct);
                    }
                    else if (limit < limits.MaxBytes)
                    {
                        return Refused(TelegramArchiveProblem.TooLarge);
                    }
                }

                kept = message with { Media = media with { FileId = fileId, Size = size } };
            }

            rows.Add(TelegramArchiveMessage.Of(import.Id, message.MessageId, TelegramImportRules.SerializeOne(kept)));
        }

        db.TelegramImports.Add(import);
        db.TelegramArchiveMessages.AddRange(rows);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Another import of the channel started meanwhile; the files put into the inbox are cleaned up by its rule.
            db.ChangeTracker.Clear();
            return Refused(TelegramArchiveProblem.Running);
        }

        return new TelegramArchiveStart(import, null);
    }

    // The files the import will ask to copy: those of the posts in the period, carried by their kind, not on the platform
    // already and not proposals the author skipped — as the import itself decides (TelegramImports).
    private async Task<HashSet<string>> FilesToCarryAsync(
        string channel, IReadOnlyList<TelegramMessageReceived> messages, TelegramImportChoices choices, CancellationToken ct)
    {
        var posts = TelegramImportRules.Posts(messages)
            .Where(p => choices.Since is not { } since || p[0].SentAt >= since)
            .Where(p => TelegramImportRules.Skipped(p, channel, choices.IncludeReposts) is null)
            .Where(p => TelegramPostConverter.MediaToStore(p).Count > 0)
            .ToList();
        var keys = posts.Select(p => p[0].MessageId.ToString(CultureInfo.InvariantCulture)).ToList();
        var numbers = posts.Select(p => p[0].MessageId).ToList();
        var there = (await db.Posts
            .Where(p => p.SourceChannel == channel && keys.Contains(p.SourceMessage!))
            .Select(p => p.SourceMessage!)
            .ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        var declined = (await db.TelegramRelays
            .Where(r => r.Channel == channel && numbers.Contains(r.Message) && r.Reason == TelegramRelayReason.Declined)
            .Select(r => r.Message)
            .ToListAsync(ct)).ToHashSet();
        return [.. posts
            .Where(p => !there.Contains(p[0].MessageId.ToString(CultureInfo.InvariantCulture)) && !declined.Contains(p[0].MessageId))
            .SelectMany(TelegramPostConverter.MediaToStore)
            .Select(m => m.FileUniqueId)];
    }

    // Copies an entry while it stays within the limit; false when it does not. The declared size is not trusted.
    private static async Task<bool> CopyAsync(ZipArchiveEntry entry, Stream target, long limit, CancellationToken ct)
    {
        if (entry.Length > limit)
        {
            return false;
        }

        await using var source = entry.Open();
        var buffer = new byte[_copyBuffer];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, ct)) > 0)
        {
            total += read;
            if (total > limit)
            {
                return false;
            }

            await target.WriteAsync(buffer.AsMemory(0, read), ct);
        }

        return true;
    }

    private static TelegramArchiveStart Refused(TelegramArchiveProblem problem) => new(null, problem);
}
