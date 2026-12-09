using Platform.Telegram.Contracts;

namespace Platform.Telegram.Gateway.Files;

/// <summary>A file Telegram is ready to give.</summary>
/// <param name="FileId">What the file was asked by.</param>
/// <param name="Path">Where the source reads it from; it may stop working, and then the source finds the file again.</param>
/// <param name="Size">The size, when Telegram tells it.</param>
internal sealed record TelegramFileLocation(string FileId, string Path, long? Size);

/// <summary>Where the gateway downloads the files of messages from: the Bot API, or the fake.</summary>
internal interface ITelegramFiles
{
    /// <summary>The largest file this source can give: 20 MB through the Bot API (ADR-0003, Ф10).</summary>
    long MaxSize { get; }

    /// <summary>
    /// Finds the file; throws <see cref="TelegramFileRefusedException"/> when Telegram will not give it, and
    /// <see cref="TelegramUnavailableException"/> or <see cref="HttpRequestException"/> when it cannot answer now.
    /// </summary>
    Task<TelegramFileLocation> LocateAsync(string fileId, CancellationToken ct);

    /// <summary>The bytes of the file from <paramref name="offset"/> to its end. A broken line breaks the stream.</summary>
    Task<Stream> OpenAsync(TelegramFileLocation file, long offset, CancellationToken ct);
}

/// <summary>Telegram will not give the file, and asking again will not help.</summary>
internal sealed class TelegramFileRefusedException(TelegramFileFailure failure)
    : Exception($"Telegram does not give the file: {failure}")
{
    public TelegramFileFailure Failure { get; } = failure;
}

/// <summary>Where the gateway puts a downloaded file: the signed address of <see cref="CopyTelegramFile.UploadUrl"/>.</summary>
internal interface IFileUploads
{
    /// <summary>
    /// Puts the file at <paramref name="path"/>; <c>false</c> when the storage refused the address, which has expired.
    /// Any other failure is thrown, so the command is tried again.
    /// </summary>
    Task<bool> PutAsync(Uri url, string path, CancellationToken ct);
}
