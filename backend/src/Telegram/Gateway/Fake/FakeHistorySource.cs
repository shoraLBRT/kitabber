using Platform.Telegram.Contracts;
using Platform.Telegram.Gateway.History;

namespace Platform.Telegram.Gateway.Fake;

/// <summary>
/// The history of the fake channel (<see cref="TelegramScenario.ChannelId"/>): the recorded posts of
/// <c>Fake/History/history.json</c>, read through the same parser as the updates, and the comments of its discussion group
/// in <c>Fake/History/comments.json</c> (E19-15). Another channel is not visible to the bot.
/// </summary>
internal sealed class FakeHistorySource(TimeProvider time) : IHistorySource
{
    /// <summary>The recording whose posts are the history.</summary>
    public const string Recording = "history";

    /// <summary>The recording of the discussion group whose threads are the comments of the past posts.</summary>
    public const string CommentsRecording = "comments";

    private readonly Lazy<IReadOnlyList<TelegramMessageReceived>> _messages = new(() =>
        [.. TelegramScenario.LoadHistory(Recording).Events(time.GetUtcNow()).Select(e => e.Message).OfType<TelegramMessageReceived>()]);

    private readonly Lazy<IReadOnlyList<TelegramMessageReceived>> _comments = new(() =>
        [.. TelegramScenario.LoadHistory(CommentsRecording).Events(time.GetUtcNow()).Select(e => e.Message).OfType<TelegramMessageReceived>()]);

    public Task<TelegramHistoryPage> ReadAsync(long channelId, int? beforeMessageId, int limit, CancellationToken ct)
    {
        if (channelId != TelegramScenario.ChannelId)
        {
            throw new TelegramHistoryRefusedException(TelegramHistoryFailure.NoAccess);
        }

        var (messages, next) = HistoryPages.Cut(_messages.Value, beforeMessageId, limit);
        return Task.FromResult(new TelegramHistoryPage(messages, next));
    }

    public Task<TelegramCommentsPage> ReadCommentsAsync(
        long channelId, int messageId, int? afterMessageId, int limit, CancellationToken ct)
    {
        if (channelId != TelegramScenario.ChannelId)
        {
            throw new TelegramHistoryRefusedException(TelegramHistoryFailure.NoAccess);
        }

        var (copy, messages, next) = HistoryPages.CutComments(_comments.Value, channelId, messageId, afterMessageId, limit);
        return Task.FromResult(new TelegramCommentsPage(copy, messages, next));
    }
}
