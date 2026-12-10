using MassTransit;

namespace Platform.Telegram.Contracts;

/// <summary>
/// The command of <see cref="ITelegramGateway.ReadHistoryAsync"/> (ADR-0241): a page of the past posts of a channel,
/// newest first. How the gateway reads them (the bot by numbers, a service account, an archive) is its own business.
/// </summary>
/// <param name="RequestId">The request the answer names; the same command may come twice.</param>
/// <param name="ChannelId">The channel as <see cref="TelegramChat.Id"/> names it.</param>
/// <param name="BeforeMessageId">Only messages with a smaller number; <c>null</c> starts from the newest.</param>
/// <param name="Limit">The most messages in the page; an album is not cut by it when the gateway can help it.</param>
[MessageUrn(TelegramMessageNames.ReadHistory)]
[EntityName(TelegramMessageNames.ReadHistory)]
public sealed record ReadTelegramHistory(Guid RequestId, long ChannelId, int? BeforeMessageId, int Limit);

/// <summary>A page of <see cref="ReadTelegramHistory"/>.</summary>
/// <param name="RequestId">The request of the command.</param>
/// <param name="ChannelId">The channel.</param>
/// <param name="Messages">
/// The messages of the page in any order, each as <see cref="TelegramMessageReceived"/> with its last edit; numbers
/// without a message (deleted, service messages) are left out.
/// </param>
/// <param name="NextBeforeMessageId">Where the next page starts; <c>null</c> when the history is read to its start.</param>
[MessageUrn(TelegramMessageNames.HistoryRead)]
[EntityName(TelegramMessageNames.HistoryRead)]
public sealed record TelegramHistoryRead(
    Guid RequestId, long ChannelId, IReadOnlyList<TelegramMessageReceived> Messages, int? NextBeforeMessageId);

/// <summary>Why the history of a channel was not read.</summary>
public enum TelegramHistoryFailure
{
    /// <summary>The gateway cannot see the channel: the bot is not its administrator, or the channel is gone.</summary>
    NoAccess,

    /// <summary>The gateway has no way to read history: none is set up, or Telegram refuses it.</summary>
    Unavailable,
}

/// <summary>The page of <see cref="ReadTelegramHistory"/> was not read.</summary>
/// <param name="RequestId">The request of the command.</param>
/// <param name="ChannelId">The channel.</param>
/// <param name="Failure">Why.</param>
[MessageUrn(TelegramMessageNames.HistoryNotRead)]
[EntityName(TelegramMessageNames.HistoryNotRead)]
public sealed record TelegramHistoryNotRead(Guid RequestId, long ChannelId, TelegramHistoryFailure Failure);

/// <summary>
/// The command of <see cref="ITelegramGateway.ReadCommentsAsync"/> (E19-15, ADR-0255): a page of the comments under a past
/// post of a channel — the replies in the thread of its copy in the discussion group — oldest first, so that a comment
/// comes after the one it replies to.
/// </summary>
/// <param name="RequestId">What the answer names; the same command may come twice.</param>
/// <param name="ChannelId">The channel as <see cref="TelegramChat.Id"/> names it.</param>
/// <param name="MessageId">The post of the channel whose comments are read.</param>
/// <param name="AfterMessageId">Only comments with a greater number (in the group); <c>null</c> starts from the first.</param>
/// <param name="Limit">The most comments in the page.</param>
[MessageUrn(TelegramMessageNames.ReadComments)]
[EntityName(TelegramMessageNames.ReadComments)]
public sealed record ReadTelegramComments(Guid RequestId, long ChannelId, int MessageId, int? AfterMessageId, int Limit);

/// <summary>A page of <see cref="ReadTelegramComments"/>.</summary>
/// <param name="RequestId">The request of the command.</param>
/// <param name="ChannelId">The channel.</param>
/// <param name="MessageId">The post of the channel.</param>
/// <param name="Copy">
/// The automatic copy of the post in the discussion group, as the group received it: it opens the post's thread.
/// <c>null</c> when the post has no comments to read — the channel has no discussion group, or the post was sent before it.
/// </param>
/// <param name="Messages">
/// The comments of the page, oldest first, each as <see cref="TelegramMessageReceived"/> of the group with its last edit,
/// <see cref="TelegramMessageReceived.ThreadId"/> (the copy) and <see cref="TelegramMessageReceived.ReplyToMessageId"/>.
/// </param>
/// <param name="NextAfterMessageId">Where the next page starts; <c>null</c> when every comment is read.</param>
[MessageUrn(TelegramMessageNames.CommentsRead)]
[EntityName(TelegramMessageNames.CommentsRead)]
public sealed record TelegramCommentsRead(
    Guid RequestId,
    long ChannelId,
    int MessageId,
    TelegramMessageReceived? Copy,
    IReadOnlyList<TelegramMessageReceived> Messages,
    int? NextAfterMessageId);

/// <summary>The comments of <see cref="ReadTelegramComments"/> were not read.</summary>
/// <param name="RequestId">The request of the command.</param>
/// <param name="ChannelId">The channel.</param>
/// <param name="MessageId">The post of the channel.</param>
/// <param name="Failure">Why: the gateway cannot see the channel, or has no way to read history (the Bot API has none).</param>
[MessageUrn(TelegramMessageNames.CommentsNotRead)]
[EntityName(TelegramMessageNames.CommentsNotRead)]
public sealed record TelegramCommentsNotRead(Guid RequestId, long ChannelId, int MessageId, TelegramHistoryFailure Failure);
