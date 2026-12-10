using Platform.Modules.Media.Contracts;
using Platform.Modules.Media.Storage;

namespace Platform.Modules.Media.Telegram;

/// <summary>Puts the files of a Telegram Desktop export into the inbox of the copies (E19-08, ADR-0253).</summary>
public sealed class TelegramArchiveFiles(IObjectStorage storage) : ITelegramArchiveFiles
{
    public async Task<string> KeepAsync(Stream content, CancellationToken cancellationToken)
    {
        var key = StorageKeys.NewTelegramInbox();
        await storage.PutAsync(key, content, "application/octet-stream", cancellationToken);
        return ITelegramArchiveFiles.Scheme + key;
    }

    /// <summary>The inbox key of a file of an export; <c>null</c> when the export lacks it or the name is not of the inbox.</summary>
    internal static string? KeyOf(string fileId)
    {
        var key = fileId[ITelegramArchiveFiles.Scheme.Length..];
        return key.StartsWith(StorageKeys.TelegramInboxPrefix, StringComparison.Ordinal)
            && key.Length == StorageKeys.TelegramInboxPrefix.Length + (StorageKeys.RandomBytes * 2)
            && key[StorageKeys.TelegramInboxPrefix.Length..].All(Uri.IsHexDigit)
                ? key
                : null;
    }

    internal static bool IsArchive(string fileId) => fileId.StartsWith(ITelegramArchiveFiles.Scheme, StringComparison.Ordinal);
}
