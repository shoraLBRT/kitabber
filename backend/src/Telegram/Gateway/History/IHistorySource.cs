using Platform.Telegram.Contracts;

namespace Platform.Telegram.Gateway.History;

/// <summary>
/// Where the gateway reads the past posts of a channel (ADR-0003, п. 3; ADR-0241). The bot by numbers through MTProto
/// (path 3.1) and the service account (3.2) are implementations of it; until #647 checks them on a real channel only
/// the fake and <see cref="UnavailableHistorySource"/> exist.
/// </summary>
internal interface IHistorySource
{
    /// <summary>The messages of <paramref name="channelId"/> before <paramref name="beforeMessageId"/>, newest first.</summary>
    /// <exception cref="TelegramHistoryRefusedException">The history is not given.</exception>
    Task<TelegramHistoryPage> ReadAsync(long channelId, int? beforeMessageId, int limit, CancellationToken ct);

    /// <summary>
    /// The comments under the post <paramref name="messageId"/> of <paramref name="channelId"/> after
    /// <paramref name="afterMessageId"/>, oldest first, with the post's copy in the discussion group (E19-15, ADR-0255).
    /// </summary>
    /// <exception cref="TelegramHistoryRefusedException">The comments are not given.</exception>
    Task<TelegramCommentsPage> ReadCommentsAsync(long channelId, int messageId, int? afterMessageId, int limit, CancellationToken ct);
}

/// <summary>A page of comments, the copy of their post in the group (<c>null</c> — none) and where the next page starts.</summary>
internal sealed record TelegramCommentsPage(
    TelegramMessageReceived? Copy, IReadOnlyList<TelegramMessageReceived> Messages, int? NextAfterMessageId);

/// <summary>A page of history and where the next one starts; <c>null</c> at the start of the channel.</summary>
internal sealed record TelegramHistoryPage(IReadOnlyList<TelegramMessageReceived> Messages, int? NextBeforeMessageId);

internal sealed class TelegramHistoryRefusedException(TelegramHistoryFailure failure)
    : Exception($"Telegram does not give the history: {failure}")
{
    public TelegramHistoryFailure Failure { get; } = failure;
}

/// <summary>
/// The source while no way to read history is set up: MTProto needs <c>api_id</c>, <c>api_hash</c> and the check of
/// #647. Every request is answered with <see cref="TelegramHistoryFailure.Unavailable"/>, so an import ends with a
/// reason instead of waiting forever.
/// </summary>
internal sealed class UnavailableHistorySource : IHistorySource
{
    public Task<TelegramHistoryPage> ReadAsync(long channelId, int? beforeMessageId, int limit, CancellationToken ct) =>
        throw new TelegramHistoryRefusedException(TelegramHistoryFailure.Unavailable);

    public Task<TelegramCommentsPage> ReadCommentsAsync(
        long channelId, int messageId, int? afterMessageId, int limit, CancellationToken ct) =>
        throw new TelegramHistoryRefusedException(TelegramHistoryFailure.Unavailable);
}

/// <summary>Cuts a page of history out of known messages, as every source must: newest first, albums whole.</summary>
public static class HistoryPages
{
    /// <summary>
    /// The messages before <paramref name="beforeMessageId"/>, at most <paramref name="limit"/> and the rest of an album
    /// the limit would cut, and the number the next page starts before.
    /// </summary>
    public static (IReadOnlyList<TelegramMessageReceived> Messages, int? NextBeforeMessageId) Cut(
        IEnumerable<TelegramMessageReceived> messages, int? beforeMessageId, int limit)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var older = messages
            .Where(m => beforeMessageId is not { } before || m.MessageId < before)
            .OrderByDescending(m => m.MessageId)
            .ToList();
        var count = Math.Min(Math.Max(limit, 1), older.Count);
        while (count < older.Count && older[count].AlbumId is { } album && album == older[count - 1].AlbumId)
        {
            count++;
        }

        var page = older.Take(count).ToList();
        return (page, count < older.Count ? page[^1].MessageId : null);
    }

    /// <summary>
    /// The comments under the post <paramref name="messageId"/> of <paramref name="channelId"/> among known messages of
    /// its discussion group (E19-15, ADR-0255): the post's automatic copy, which opens its thread, and the messages of the
    /// thread after <paramref name="afterMessageId"/>, oldest first, at most <paramref name="limit"/>; no copy — no comments.
    /// </summary>
    public static (TelegramMessageReceived? Copy, IReadOnlyList<TelegramMessageReceived> Messages, int? NextAfterMessageId) CutComments(
        IEnumerable<TelegramMessageReceived> groupMessages, long channelId, int messageId, int? afterMessageId, int limit)
    {
        ArgumentNullException.ThrowIfNull(groupMessages);
        var known = groupMessages.ToList();
        var copy = known.FirstOrDefault(m => m.Chat.Kind == TelegramChatKind.Group
            && m.Forward is { Automatic: true } forward && forward.ChatId == channelId && forward.MessageId == messageId);
        if (copy is null)
        {
            return (null, [], null);
        }

        var thread = known
            .Where(m => m.Chat.Id == copy.Chat.Id && m.ThreadId == copy.MessageId && m.MessageId != copy.MessageId
                && (afterMessageId is not { } after || m.MessageId > after))
            .OrderBy(m => m.MessageId)
            .ToList();
        var page = thread.Take(Math.Max(limit, 1)).ToList();
        return (copy, page, page.Count < thread.Count ? page[^1].MessageId : null);
    }
}
