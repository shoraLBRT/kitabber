using System.Text.Json.Serialization;
using MassTransit;

namespace Platform.Telegram.Contracts;

/// <summary>
/// A message of a channel or of its discussion group: new, or edited when <see cref="EditedAt"/> is set. Raw facts: what
/// becomes of them is decided by the core. The pair <see cref="TelegramChat.Id"/> and <see cref="MessageId"/> is the
/// key of the message; the same event may come again, and an older version after a newer one (<see cref="Supersedes"/>).
/// </summary>
[MessageUrn(TelegramMessageNames.MessageReceived)]
[EntityName(TelegramMessageNames.MessageReceived)]
public sealed record TelegramMessageReceived
{
    /// <summary>Telegram's number of the event. Grows, but starts anew from any number after a quiet week.</summary>
    public required long UpdateId { get; init; }

    /// <summary>When the gateway received the event.</summary>
    public required DateTimeOffset ReceivedAt { get; init; }

    public required TelegramChat Chat { get; init; }

    /// <summary>Unique in the chat only: a post and its copy in the discussion group have different numbers.</summary>
    public required int MessageId { get; init; }

    public required DateTimeOffset SentAt { get; init; }

    public DateTimeOffset? EditedAt { get; init; }

    /// <summary>Common to the messages of one album; nothing tells that the album is complete.</summary>
    public string? AlbumId { get; init; }

    /// <summary>In a discussion group: the number of the first message of the thread, the copy of the post.</summary>
    public int? ThreadId { get; init; }

    /// <summary>The message of the same chat this one answers.</summary>
    public int? ReplyToMessageId { get; init; }

    /// <summary>Who wrote it in a group; <c>null</c> for a post of a channel.</summary>
    public TelegramSender? Sender { get; init; }

    public TelegramForward? Forward { get; init; }

    /// <summary>The text of the message or the caption of its media; empty when there is none.</summary>
    public string Text { get; init; } = string.Empty;

    /// <summary>The markup of <see cref="Text"/>.</summary>
    public IReadOnlyList<TelegramTextEntity> Entities { get; init; } = [];

    /// <summary>The file of the message; the gateway fetches it by <see cref="TelegramMedia.FileId"/>.</summary>
    public TelegramMedia? Media { get; init; }

    /// <summary>The poll of the message (ADR-0239); such a message has no text and no media.</summary>
    public TelegramPoll? Poll { get; init; }

    /// <summary>
    /// The block markup of the message (<c>rich_message</c>, ADR-0246): headings, lists, tables, formulas, galleries. A
    /// message with it usually has no text and no media of its own.
    /// </summary>
    public TelegramRichMessage? RichMessage { get; init; }

    /// <summary>
    /// Content this contract does not carry, by its name in the Bot API, such as <c>checklist</c>. A message without text,
    /// media, poll, block markup and this is of a kind the gateway does not know yet: the original still has it.
    /// </summary>
    public IReadOnlyList<string> OtherContent { get; init; } = [];

    /// <summary>When this version of the message appeared.</summary>
    [JsonIgnore]
    public DateTimeOffset RevisedAt => EditedAt ?? SentAt;

    /// <summary>Whether this version is newer than the one seen before, given by its time and event number.</summary>
    public bool Supersedes(DateTimeOffset revisedAt, long updateId) =>
        RevisedAt > revisedAt || (RevisedAt == revisedAt && UpdateId > updateId);
}

public enum TelegramChatKind
{
    Channel,
    Group,
}

/// <param name="Id">The id as the Bot API writes it: negative, <c>-100…</c> for channels and their groups.</param>
/// <param name="Kind">A channel or a group.</param>
/// <param name="Title">The title at the time of the event.</param>
/// <param name="Username">The public name without <c>@</c>; a private chat has none.</param>
public sealed record TelegramChat(long Id, TelegramChatKind Kind, string Title, string? Username);

public enum TelegramSenderKind
{
    Person,

    /// <summary>A channel, or a group for its anonymous administrator.</summary>
    Chat,
}

/// <summary>Who wrote a message or changed an access: personal data, not to be logged.</summary>
public sealed record TelegramSender(TelegramSenderKind Kind, long Id, string Name, string? Username);

/// <param name="ChatId">The channel or group the message comes from; <c>null</c> when a person wrote it.</param>
/// <param name="MessageId">Its number there, known for channels.</param>
/// <param name="Automatic">The copy of a channel's post that Telegram puts into the discussion group.</param>
public sealed record TelegramForward(long? ChatId, int? MessageId, bool Automatic);

/// <param name="Type">The type as the Bot API names it: <c>bold</c>, <c>text_link</c>, <c>pre</c>, …; new ones may come.</param>
/// <param name="Offset">Start in UTF-16 units, as in a .NET string.</param>
/// <param name="Length">Length in UTF-16 units.</param>
/// <param name="Url">The address of a <c>text_link</c>.</param>
/// <param name="Language">The language of a <c>pre</c>.</param>
public sealed record TelegramTextEntity(string Type, int Offset, int Length, string? Url = null, string? Language = null);

/// <summary>A file as Telegram describes it; a photo is its largest size.</summary>
/// <param name="Kind">
/// <c>photo</c>, <c>video</c>, <c>animation</c>, <c>audio</c>, <c>document</c>, <c>voice</c>, <c>video_note</c> or <c>sticker</c>.
/// </param>
/// <param name="FileId">What the gateway's bot fetches the file by; another bot cannot use it.</param>
/// <param name="FileUniqueId">The same for the same file at any time.</param>
public sealed record TelegramMedia(string Kind, string FileId, string FileUniqueId)
{
    public long? Size { get; init; }

    public string? MimeType { get; init; }

    public string? FileName { get; init; }

    public int? Width { get; init; }

    public int? Height { get; init; }

    public int? DurationSeconds { get; init; }

    /// <summary>Hidden until the reader opens it.</summary>
    public bool Spoiler { get; init; }
}

/// <summary>A poll as the channel shows it; votes are not carried, and a quiz comes as a poll without its answer.</summary>
/// <param name="Question">The question as plain text.</param>
/// <param name="Options">The texts of the options in their order.</param>
/// <param name="Anonymous">Whether the voters are hidden.</param>
/// <param name="Multiple">Whether several options may be chosen.</param>
public sealed record TelegramPoll(string Question, IReadOnlyList<string> Options, bool Anonymous, bool Multiple);
