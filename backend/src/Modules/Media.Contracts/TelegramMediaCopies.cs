using MassTransit;

namespace Platform.Modules.Media.Contracts;

/// <summary>The names of the Telegram copy messages on the wire.</summary>
public static class TelegramMediaMessageNames
{
    public const string Copy = "media.telegram.copy.v1";
    public const string CopyFinished = "media.telegram.copy-finished.v1";
}

/// <summary>A file of a Telegram message as the gateway described it (<c>TelegramMedia</c>).</summary>
/// <param name="Kind"><c>photo</c>, <c>video</c>, <c>animation</c>, <c>audio</c>, <c>document</c>, <c>voice</c> or <c>video_note</c>.</param>
/// <param name="FileId">What the gateway fetches the file by.</param>
/// <param name="FileUniqueId">The same for the same file at any time: the key of the copy.</param>
/// <param name="Size">The size Telegram told, if it did.</param>
/// <param name="FileName">The name of a document.</param>
public sealed record TelegramMediaFile(string Kind, string FileId, string FileUniqueId, long? Size = null, string? FileName = null);

/// <summary>
/// Copies the files of a Telegram post into the media library of <paramref name="OwnerAccountId"/> (E19-06, ADR-0240).
/// Each file ends with <see cref="TelegramMediaCopyFinished"/>; a file copied or refused before is not copied again,
/// its event comes again. Publish it with the module's outbox and wait for the events, or ask
/// <see cref="ITelegramMediaCopies"/>.
/// </summary>
[MessageUrn(TelegramMediaMessageNames.Copy)]
[EntityName(TelegramMediaMessageNames.Copy)]
public sealed record CopyTelegramMedia(Guid OwnerAccountId, IReadOnlyList<TelegramMediaFile> Files);

/// <summary>Why a file of Telegram is not in the library. The post names it with a link to the original instead.</summary>
public enum TelegramMediaFailure
{
    /// <summary>Larger than the platform's limit of its kind, or than the gateway can download.</summary>
    TooLarge = 1,

    /// <summary>Not a format the platform accepts.</summary>
    UnsupportedType = 2,

    /// <summary>Telegram did not give it.</summary>
    Unavailable = 3,
}

/// <summary>A file of <see cref="CopyTelegramMedia"/> is copied, or will not be.</summary>
/// <param name="OwnerAccountId">Whose library.</param>
/// <param name="FileUniqueId">The file.</param>
/// <param name="MediaFileId">The uploaded file in the library; <c>null</c> when it was not copied.</param>
/// <param name="Size">Its size in bytes.</param>
/// <param name="Failure">Why it was not copied; <c>null</c> when it was.</param>
[MessageUrn(TelegramMediaMessageNames.CopyFinished)]
[EntityName(TelegramMediaMessageNames.CopyFinished)]
public sealed record TelegramMediaCopyFinished(
    Guid OwnerAccountId, string FileUniqueId, Guid? MediaFileId, long? Size, TelegramMediaFailure? Failure);

/// <summary>How the copy of one file stands.</summary>
/// <param name="FileUniqueId">The file.</param>
/// <param name="Finished">Whether it is copied or refused; <c>false</c> while the gateway works on it.</param>
/// <param name="MediaFileId">The uploaded file when it is copied.</param>
/// <param name="Size">Its size.</param>
/// <param name="Failure">Why it was not copied.</param>
public sealed record TelegramMediaCopy(string FileUniqueId, bool Finished, Guid? MediaFileId, long? Size, TelegramMediaFailure? Failure);

/// <summary>The copies of Telegram files of an owner (E19-06, ADR-0240).</summary>
public interface ITelegramMediaCopies
{
    /// <summary>The copies of these files that were asked for; a file never asked for is not in the list.</summary>
    Task<IReadOnlyList<TelegramMediaCopy>> FindAsync(
        Guid ownerAccountId, IReadOnlyCollection<string> fileUniqueIds, CancellationToken cancellationToken);
}

/// <summary>
/// The files of a Telegram Desktop export (E19-08, ADR-0253): the archive is unpacked by the core, not the gateway, so its
/// files are put into the inbox here and named in <see cref="TelegramMediaFile.FileId"/> as
/// <c><see cref="Scheme"/>&lt;key&gt;</c>. <see cref="CopyTelegramMedia"/> then takes such a file from the inbox into
/// the library by the same upload as a file the gateway copied; <see cref="Scheme"/> alone names a file the export lacks.
/// </summary>
public interface ITelegramArchiveFiles
{
    /// <summary>The <see cref="TelegramMediaFile.FileId"/> of a file that is not in the export.</summary>
    public const string Scheme = "archive:";

    /// <summary>Puts the file into the inbox and gives the <see cref="TelegramMediaFile.FileId"/> to copy it by.</summary>
    Task<string> KeepAsync(Stream content, CancellationToken cancellationToken);
}
