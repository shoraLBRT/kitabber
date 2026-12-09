using MassTransit;

namespace Platform.Telegram.Contracts;

/// <summary>
/// The command of <see cref="ITelegramGateway.CopyFileAsync"/> (ADR-0240). The gateway holds no key of the storage: it
/// puts the file with a plain HTTP <c>PUT</c> to <paramref name="UploadUrl"/>, a signed address the core made for one key
/// of the storage's inbox, valid until <paramref name="UploadUrlExpiresAt"/>.
/// </summary>
/// <param name="CopyId">The copy the answer names; the same command may come twice, and the gateway copies it again.</param>
/// <param name="FileId">The file as <see cref="TelegramMedia.FileId"/> names it.</param>
/// <param name="Limit">The most bytes the core accepts for the file; a larger one is not downloaded.</param>
/// <param name="UploadUrl">Where to put the file: a secret, not to be logged.</param>
/// <param name="UploadUrlExpiresAt">When the address stops working.</param>
[MessageUrn(TelegramMessageNames.CopyFile)]
[EntityName(TelegramMessageNames.CopyFile)]
public sealed record CopyTelegramFile(
    Guid CopyId,
    string FileId,
    long Limit,
    Uri UploadUrl,
    DateTimeOffset UploadUrlExpiresAt);

/// <summary>The file of <see cref="CopyTelegramFile"/> is in the storage under the key its upload address names.</summary>
/// <param name="CopyId">The copy of the command.</param>
/// <param name="Size">The size in bytes.</param>
[MessageUrn(TelegramMessageNames.FileCopied)]
[EntityName(TelegramMessageNames.FileCopied)]
public sealed record TelegramFileCopied(Guid CopyId, long Size);

/// <summary>Why a file was not copied.</summary>
public enum TelegramFileFailure
{
    /// <summary>Larger than <see cref="CopyTelegramFile.Limit"/>, or than the gateway can download.</summary>
    TooLarge,

    /// <summary>Telegram does not give the file: it is deleted, or the bot cannot see it.</summary>
    Unavailable,

    /// <summary>The upload address expired before the file was put: the core may ask again with a new one.</summary>
    Expired,
}

/// <summary>The file of <see cref="CopyTelegramFile"/> was not copied.</summary>
/// <param name="CopyId">The copy of the command.</param>
/// <param name="Failure">Why.</param>
[MessageUrn(TelegramMessageNames.FileNotCopied)]
[EntityName(TelegramMessageNames.FileNotCopied)]
public sealed record TelegramFileNotCopied(Guid CopyId, TelegramFileFailure Failure);
