namespace Platform.Telegram.Contracts;

/// <summary>
/// The Telegram gateway as the core sees it (ADR-0003, ADR-0236): commands go to it through the queue and wait there
/// while it is away, the answers and everything that happens in the channels come back as events (<see
/// cref="TelegramMessageReceived"/>, <see cref="TelegramAccessChanged"/>, …), never as a return value. A task that needs
/// something new from Telegram adds a method here, a command and an event beside it.
/// </summary>
public interface ITelegramGateway
{
    /// <summary>
    /// Asks the gateway how it is; it answers with <see cref="TelegramGatewayStatusReported"/> of the same
    /// <paramref name="requestId"/>. No answer means that the gateway does not run or has no way to the broker.
    /// </summary>
    Task RequestStatusAsync(Guid requestId, CancellationToken ct = default);

    /// <summary>
    /// Asks the gateway to copy a file of a message into the platform's storage (ADR-0240): it downloads the file, resuming
    /// where a broken download stopped, and puts it to <see cref="CopyTelegramFile.UploadUrl"/>. It answers with
    /// <see cref="TelegramFileCopied"/> or <see cref="TelegramFileNotCopied"/> of the same <see cref="CopyTelegramFile.CopyId"/>.
    /// </summary>
    Task CopyFileAsync(CopyTelegramFile command, CancellationToken ct = default);

    /// <summary>
    /// Asks the gateway for a page of a channel's history, newest first (ADR-0241): the messages before
    /// <see cref="ReadTelegramHistory.BeforeMessageId"/>. It answers with <see cref="TelegramHistoryRead"/> or
    /// <see cref="TelegramHistoryNotRead"/> of the same <see cref="ReadTelegramHistory.RequestId"/>.
    /// </summary>
    Task ReadHistoryAsync(ReadTelegramHistory command, CancellationToken ct = default);

    /// <summary>
    /// Asks the gateway for a page of the comments under a past post of a channel, oldest first (E19-15, ADR-0255). It
    /// answers with <see cref="TelegramCommentsRead"/> or <see cref="TelegramCommentsNotRead"/> of the same
    /// <see cref="ReadTelegramComments.RequestId"/>.
    /// </summary>
    Task ReadCommentsAsync(ReadTelegramComments command, CancellationToken ct = default);

    /// <summary>
    /// Asks the gateway to publish an announcement of a platform's post in a channel (FR-TG-8, E19-19, ADR-0257). It
    /// answers with <see cref="TelegramAnnouncementSent"/> or <see cref="TelegramAnnouncementNotSent"/> of the same
    /// <see cref="SendTelegramAnnouncement.RequestId"/>; while Telegram asks to wait (ADR-0003, Ф11) the command waits.
    /// </summary>
    Task AnnounceAsync(SendTelegramAnnouncement command, CancellationToken ct = default);
}
