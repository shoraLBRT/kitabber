using MassTransit;

namespace Platform.Telegram.Contracts;

public enum TelegramAccess
{
    /// <summary>The bot is not in the chat: it left, was removed or banned.</summary>
    None,

    /// <summary>In the chat without an administrator's rights: in a group it does not see the messages.</summary>
    Member,

    Administrator,
}

/// <summary>The place of the bridge's bot in a channel or a group changed.</summary>
/// <param name="ChangedBy">Who changed it: personal data, not to be logged.</param>
[MessageUrn(TelegramMessageNames.AccessChanged)]
[EntityName(TelegramMessageNames.AccessChanged)]
public sealed record TelegramAccessChanged(
    long UpdateId,
    DateTimeOffset ReceivedAt,
    DateTimeOffset OccurredAt,
    TelegramChat Chat,
    TelegramAccess Access,
    TelegramSender ChangedBy);
