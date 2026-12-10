namespace Platform.Telegram.Contracts;

/// <summary>
/// The queues between the core and the gateway (ADR-0236). Each side names the queue it writes to, so nothing is lost
/// while the other one has never started; the gateway's user of the broker needs rights to these two only.
/// </summary>
public static class TelegramQueues
{
    /// <summary>From the gateway to the core, read by one consumer at a time: the order of the events is kept.</summary>
    public const string Events = "telegram-events";

    /// <summary>From the core to the gateway.</summary>
    public const string Commands = "telegram-commands";

    /// <summary>The address to send events to; its arguments must match the queue's, whoever creates it first.</summary>
    public static Uri EventsAddress { get; } = new($"queue:{Events}?singleactiveconsumer=true");

    /// <summary>The address to send commands to.</summary>
    public static Uri CommandsAddress { get; } = new($"queue:{Commands}");
}

/// <summary>
/// The names of the messages on the wire. The gateway is deployed apart from the core, so the two may differ in version:
/// a new optional field keeps the name, anything else is a new message with the next number beside the old one.
/// </summary>
public static class TelegramMessageNames
{
    public const string MessageReceived = "telegram.message.received.v1";
    public const string AccessChanged = "telegram.access.changed.v1";
    public const string StatusReported = "telegram.gateway.status.reported.v1";
    public const string ReportStatus = "telegram.gateway.status.report.v1";
    public const string CopyFile = "telegram.file.copy.v1";
    public const string FileCopied = "telegram.file.copied.v1";
    public const string FileNotCopied = "telegram.file.not-copied.v1";
    public const string ReadHistory = "telegram.history.read.v1";
    public const string HistoryRead = "telegram.history.page.v1";
    public const string HistoryNotRead = "telegram.history.not-read.v1";
    public const string ReadComments = "telegram.comments.read.v1";
    public const string CommentsRead = "telegram.comments.page.v1";
    public const string CommentsNotRead = "telegram.comments.not-read.v1";
    public const string SendAnnouncement = "telegram.announcement.send.v1";
    public const string AnnouncementSent = "telegram.announcement.sent.v1";
    public const string AnnouncementNotSent = "telegram.announcement.not-sent.v1";
}
