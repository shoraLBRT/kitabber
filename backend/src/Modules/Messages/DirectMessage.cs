namespace Platform.Modules.Messages;

/// <summary>A message of a <see cref="Dialog"/> (E13-01, ADR-0201).</summary>
public sealed class DirectMessage
{
    /// <summary>The longest text, in characters (FR-MSG: the limit of a message's length).</summary>
    public const int TextMaxLength = 4000;

    /// <summary>A version 7 id: it grows with the time of sending.</summary>
    public required Guid Id { get; init; }

    public required Guid DialogId { get; init; }

    public required Guid SenderAccountId { get; init; }

    /// <summary>The text: no space around it, lines ended by <c>\n</c>.</summary>
    public required string Text { get; init; }

    public required DateTimeOffset SentAt { get; init; }

    /// <summary>
    /// The key the sender's page gave the message (ADR-0203): a repeated send with the same key returns this message
    /// instead of adding another. Unique per sender; <c>null</c> when the page gave none.
    /// </summary>
    public Guid? ClientId { get; init; }
}
