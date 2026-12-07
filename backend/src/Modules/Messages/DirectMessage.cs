namespace Platform.Modules.Messages;

/// <summary>A message of a <see cref="Dialog"/> (E13-01, ADR-0201).</summary>
public sealed class DirectMessage
{
    /// <summary>The longest text, in characters (FR-MSG: the limit of a message's length).</summary>
    public const int TextMaxLength = 4000;

    /// <summary>The most pictures a message takes (E13-04, ADR-0215).</summary>
    public const int MaxImages = 4;

    /// <summary>How long after sending the sender may change the text (E13-05, ADR-0216); deleting has no limit.</summary>
    public static readonly TimeSpan EditWindow = TimeSpan.FromHours(24);

    /// <summary>A version 7 id: it grows with the time of sending.</summary>
    public required Guid Id { get; init; }

    public required Guid DialogId { get; init; }

    public required Guid SenderAccountId { get; init; }

    /// <summary>The text: no space around it, lines ended by <c>\n</c>; empty only in a message with pictures.</summary>
    public required string Text { get; set; }

    public required DateTimeOffset SentAt { get; init; }

    /// <summary>When the text was last changed (E13-05, ADR-0216); <c>null</c> if never. Earlier texts are not kept.</summary>
    public DateTimeOffset? EditedAt { get; private set; }

    /// <summary>The end of <see cref="EditWindow"/>: from this moment the text cannot be changed.</summary>
    public DateTimeOffset EditableUntil => SentAt + EditWindow;

    /// <summary>
    /// The key the sender's page gave the message (ADR-0203): a repeated send with the same key returns this message
    /// instead of adding another. Unique per sender; <c>null</c> when the page gave none.
    /// </summary>
    public Guid? ClientId { get; init; }

    /// <summary>The pictures (E13-04, ADR-0215), by <see cref="MessageImage.Position"/>; read only when included.</summary>
    public List<MessageImage> Images { get; init; } = [];

    /// <summary>
    /// Puts <paramref name="text"/> in place of the text. <see cref="EditedAt"/> grows with every change even when two fall
    /// on one tick or the clocks of two servers differ: the pages keep the version with the later one.
    /// </summary>
    public void Edit(string text, DateTimeOffset now)
    {
        var next = EditedAt is { } last && last >= now ? last.AddMicroseconds(1) : now;
        Text = text;
        EditedAt = next;
    }
}

/// <summary>
/// The sender's key of a deleted message (E13-05, ADR-0216): nothing else of the message is kept. A send repeated with it
/// after the deletion (the page never got the answer) is refused instead of bringing the message back.
/// </summary>
public sealed class DeletedMessageKey
{
    public required Guid SenderAccountId { get; init; }

    public required Guid ClientId { get; init; }
}
