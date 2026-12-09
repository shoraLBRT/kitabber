using Platform.Telegram.Gateway.BotApi;
using Platform.Telegram.Gateway.Files;

namespace Platform.Telegram.Gateway.Fake;

/// <summary>
/// The files of the fake (ADR-0240): every file of a scenario is the same small picture, so a local stand shows the
/// copied media without Telegram; a file added by <see cref="Add"/> is what it was given.
/// </summary>
public sealed class FakeTelegramFiles : ITelegramFiles
{
    /// <summary>A PNG of one pixel: what every file of the fake is, unless added otherwise.</summary>
    public static readonly byte[] Picture = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    private readonly Dictionary<string, byte[]?> _files = [];

    public long MaxSize => BotApiFiles.BotApiLimit;

    /// <summary>Gives <paramref name="content"/> for <paramref name="fileId"/>; <c>null</c> makes the file unavailable.</summary>
    public void Add(string fileId, byte[]? content)
    {
        lock (_files)
        {
            _files[fileId] = content;
        }
    }

    /// <summary>The bytes of the file, or <c>null</c> when Telegram would not give it.</summary>
    public byte[]? Content(string fileId)
    {
        lock (_files)
        {
            return _files.TryGetValue(fileId, out var content) ? content : Picture;
        }
    }

    Task<TelegramFileLocation> ITelegramFiles.LocateAsync(string fileId, CancellationToken ct) =>
        Content(fileId) is { } content
            ? Task.FromResult(new TelegramFileLocation(fileId, fileId, content.LongLength))
            : throw new TelegramFileRefusedException(Contracts.TelegramFileFailure.Unavailable);

    Task<Stream> ITelegramFiles.OpenAsync(TelegramFileLocation file, long offset, CancellationToken ct)
    {
        var content = Content(file.FileId) ?? throw new TelegramFileRefusedException(Contracts.TelegramFileFailure.Unavailable);
        return Task.FromResult<Stream>(new MemoryStream(content, (int)Math.Min(offset, content.Length), content.Length - (int)Math.Min(offset, content.Length), writable: false));
    }
}
