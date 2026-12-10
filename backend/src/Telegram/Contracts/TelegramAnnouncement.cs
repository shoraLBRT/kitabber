using MassTransit;

namespace Platform.Telegram.Contracts;

/// <summary>
/// The command of <see cref="ITelegramGateway.AnnounceAsync"/> (FR-TG-8, E19-19, ADR-0257): the bot publishes in the
/// channel a message of <paramref name="Title"/>, <paramref name="Excerpt"/> and a link to <paramref name="Url"/>, whose
/// preview shows the post's picture. The gateway writes the markup itself; the texts come as they are.
/// </summary>
/// <param name="RequestId">The announcement the answer names; the same command may come twice.</param>
/// <param name="ChannelId">The channel, where the bot is an administrator allowed to post.</param>
/// <param name="Title">The post's title; empty when it has none.</param>
/// <param name="Excerpt">The start of the post's text; empty when it has none.</param>
/// <param name="Url">The post on the platform.</param>
/// <param name="LinkText">The text of the link.</param>
[MessageUrn(TelegramMessageNames.SendAnnouncement)]
[EntityName(TelegramMessageNames.SendAnnouncement)]
public sealed record SendTelegramAnnouncement(
    Guid RequestId,
    long ChannelId,
    string Title,
    string Excerpt,
    Uri Url,
    string LinkText);

/// <summary>The announcement of <see cref="SendTelegramAnnouncement"/> is in the channel as <paramref name="MessageId"/>.</summary>
/// <param name="RequestId">The announcement of the command.</param>
/// <param name="ChannelId">The channel.</param>
/// <param name="MessageId">The bot's message in the channel: the bridge never carries it back (ADR-0003, В12).</param>
[MessageUrn(TelegramMessageNames.AnnouncementSent)]
[EntityName(TelegramMessageNames.AnnouncementSent)]
public sealed record TelegramAnnouncementSent(Guid RequestId, long ChannelId, int MessageId);

/// <summary>Why an announcement was not published.</summary>
public enum TelegramAnnouncementFailure
{
    /// <summary>The bot is not in the channel, or may not post there.</summary>
    NoAccess,

    /// <summary>Telegram refused the message itself.</summary>
    Rejected,
}

/// <summary>The announcement of <see cref="SendTelegramAnnouncement"/> was not published.</summary>
/// <param name="RequestId">The announcement of the command.</param>
/// <param name="ChannelId">The channel.</param>
/// <param name="Failure">Why.</param>
[MessageUrn(TelegramMessageNames.AnnouncementNotSent)]
[EntityName(TelegramMessageNames.AnnouncementNotSent)]
public sealed record TelegramAnnouncementNotSent(Guid RequestId, long ChannelId, TelegramAnnouncementFailure Failure);
