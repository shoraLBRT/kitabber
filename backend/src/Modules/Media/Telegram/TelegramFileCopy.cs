using Platform.Modules.Media.Contracts;

namespace Platform.Modules.Media.Telegram;

public enum TelegramFileCopyStatus
{
    /// <summary>The gateway was asked and has not answered.</summary>
    Pending,

    /// <summary>The file is in the library.</summary>
    Stored,

    /// <summary>The file will not be in the library: <see cref="TelegramFileCopy.Failure"/> says why.</summary>
    Refused,
}

/// <summary>
/// The copy of one file of Telegram into the library of one owner (E19-06, ADR-0240), keyed by the owner and
/// <see cref="FileUniqueId"/>, so the same file is copied once. <see cref="RequestId"/> names the latest command to the
/// gateway; an answer to an older one is ignored.
/// </summary>
public sealed class TelegramFileCopy
{
    public const int FileIdMaxLength = 512;
    public const int FileUniqueIdMaxLength = 128;
    public const int KindMaxLength = 16;

    private TelegramFileCopy()
    {
    }

    public Guid Id { get; private init; }

    public Guid OwnerAccountId { get; private init; }

    public string FileUniqueId { get; private init; } = string.Empty;

    public string FileId { get; private set; } = string.Empty;

    public string Kind { get; private init; } = string.Empty;

    public string? FileName { get; private set; }

    /// <summary>Where the gateway puts the file: a key of the inbox, <see cref="Storage.StorageKeys.TelegramInboxPrefix"/>.</summary>
    public string InboxKey { get; private init; } = string.Empty;

    public Guid RequestId { get; private set; }

    /// <summary>When the upload address of the latest command expires: a pending copy older than that is asked again.</summary>
    public DateTimeOffset RequestExpiresAt { get; private set; }

    /// <summary>How many commands went to the gateway.</summary>
    public int Requests { get; private set; }

    public TelegramFileCopyStatus Status { get; private set; }

    public TelegramMediaFailure? Failure { get; private set; }

    public Guid? MediaFileId { get; private set; }

    public long? Size { get; private set; }

    public DateTimeOffset CreatedAt { get; private init; }

    public DateTimeOffset? FinishedAt { get; private set; }

    public bool Finished => Status != TelegramFileCopyStatus.Pending;

    public static TelegramFileCopy Create(Guid ownerAccountId, TelegramMediaFile file, string inboxKey, DateTimeOffset now) => new()
    {
        Id = Guid.NewGuid(),
        OwnerAccountId = ownerAccountId,
        FileUniqueId = file.FileUniqueId,
        FileId = file.FileId,
        Kind = file.Kind,
        FileName = file.FileName,
        InboxKey = inboxKey,
        CreatedAt = now,
    };

    /// <summary>A new command: a new request and upload address; the file id is the freshest one known.</summary>
    public Guid Request(string fileId, DateTimeOffset expiresAt)
    {
        FileId = fileId;
        RequestId = Guid.NewGuid();
        RequestExpiresAt = expiresAt;
        Requests++;
        Status = TelegramFileCopyStatus.Pending;
        return RequestId;
    }

    public void Store(Guid mediaFileId, long size, DateTimeOffset now)
    {
        Status = TelegramFileCopyStatus.Stored;
        MediaFileId = mediaFileId;
        Size = size;
        Failure = null;
        FinishedAt = now;
    }

    public void Refuse(TelegramMediaFailure failure, DateTimeOffset now)
    {
        Status = TelegramFileCopyStatus.Refused;
        Failure = failure;
        FinishedAt = now;
    }

    public TelegramMediaCopyFinished FinishedEvent() =>
        new(OwnerAccountId, FileUniqueId, MediaFileId, Size, Failure);

    public TelegramMediaCopy State() => new(FileUniqueId, Finished, MediaFileId, Size, Failure);
}
