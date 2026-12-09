using Microsoft.Extensions.Logging;
using Platform.Telegram.Contracts;

namespace Platform.Telegram.Gateway.Files;

/// <param name="Folder">Where the files are downloaded to before they go to the storage; it outlives a restart.</param>
/// <param name="RetryPause">The first pause after a broken download; it doubles up to a minute.</param>
internal sealed record FileCopierOptions(string Folder, TimeSpan RetryPause);

/// <summary>
/// Copies a file of a message into the platform's storage (ADR-0240): downloads it into <see cref="FileCopierOptions.Folder"/>
/// and puts it to the signed address. A broken download goes on from the bytes already on the disk, also after a
/// restart: the part file is named by the copy. The file is never larger than the limit of the command: a known size
/// above it is refused before the download, an unknown one as soon as the bytes pass it.
/// </summary>
internal sealed partial class FileCopier(
    ITelegramFiles files, IFileUploads uploads, FileCopierOptions options, TimeProvider time, ILogger<FileCopier> log)
{
    /// <summary>Broken downloads in a row without a byte of progress before the copy gives up for now.</summary>
    public const int AttemptsWithoutProgress = 5;

    private static readonly TimeSpan _longestPause = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Copies the file; the answer is <see cref="TelegramFileCopied"/> or <see cref="TelegramFileNotCopied"/>. Throws when
    /// Telegram or the storage cannot be reached now: the part file stays for the next attempt.
    /// </summary>
    public async Task<object> CopyAsync(CopyTelegramFile command, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command);
        var part = PartPath(command.CopyId);
        Directory.CreateDirectory(options.Folder);
        if (time.GetUtcNow() >= command.UploadUrlExpiresAt)
        {
            return NotCopied(command, part, TelegramFileFailure.Expired);
        }

        TelegramFileLocation file;
        try
        {
            file = await files.LocateAsync(command.FileId, ct);
        }
        catch (TelegramFileRefusedException refused)
        {
            return NotCopied(command, part, refused.Failure);
        }

        var limit = Math.Min(command.Limit, files.MaxSize);
        if (file.Size > limit)
        {
            return NotCopied(command, part, TelegramFileFailure.TooLarge);
        }

        if (await DownloadAsync(file, part, limit, ct) is not { } size)
        {
            return NotCopied(command, part, TelegramFileFailure.TooLarge);
        }

        if (!await uploads.PutAsync(command.UploadUrl, part, ct))
        {
            return NotCopied(command, part, TelegramFileFailure.Expired);
        }

        File.Delete(part);
        return new TelegramFileCopied(command.CopyId, size);
    }

    /// <summary>The part file of a copy.</summary>
    public string PartPath(Guid copyId) => Path.Combine(options.Folder, $"{copyId:N}.part");

    private static TelegramFileNotCopied NotCopied(CopyTelegramFile command, string part, TelegramFileFailure failure)
    {
        File.Delete(part);
        return new TelegramFileNotCopied(command.CopyId, failure);
    }

    // The size, or null when the bytes pass the limit.
    private async Task<long?> DownloadAsync(TelegramFileLocation file, string part, long limit, CancellationToken ct)
    {
        var buffer = new byte[81920];
        var failures = 0;
        while (true)
        {
            await using var output = new FileStream(part, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, 1, useAsync: true);
            var written = output.Seek(0, SeekOrigin.End);
            var start = written;
            if (written > limit)
            {
                return null;
            }

            if (file.Size is { } known && written == known)
            {
                return written;
            }

            try
            {
                await using (var input = await files.OpenAsync(file, written, ct))
                {
                    int read;
                    while ((read = await input.ReadAsync(buffer, ct)) > 0)
                    {
                        if (written + read > limit)
                        {
                            return null;
                        }

                        await output.WriteAsync(buffer.AsMemory(0, read), ct);
                        written += read;
                    }
                }

                if (file.Size is not { } expected || written == expected)
                {
                    return written;
                }

                // More bytes than Telegram told of: the part does not belong to this file, so it starts anew.
                if (written > expected)
                {
                    output.SetLength(0);
                    throw new IOException("The download is longer than the file.");
                }

                throw new IOException("The download ended before the file did.");
            }
            catch (Exception error) when (error is IOException or HttpRequestException or TelegramUnavailableException
                && !ct.IsCancellationRequested)
            {
                failures = written > start ? 1 : failures + 1;
                if (failures >= AttemptsWithoutProgress)
                {
                    throw;
                }

                LogBroken(log, written, failures);
                var pause = TimeSpan.FromTicks(Math.Min(
                    options.RetryPause.Ticks * (1L << Math.Min(failures - 1, 16)), _longestPause.Ticks));
                await output.DisposeAsync();
                await Task.Delay(pause, time, ct);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "A Telegram file download broke at {Bytes} bytes; it goes on from there (attempt {Attempt})")]
    private static partial void LogBroken(ILogger logger, long bytes, int attempt);
}
