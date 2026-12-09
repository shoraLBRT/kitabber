using Platform.Telegram.Contracts;
using Platform.Telegram.Gateway.History;

namespace Platform.Telegram.Gateway.Fake;

/// <summary>
/// The history of the fake channel (<see cref="TelegramScenario.ChannelId"/>): the recorded posts of
/// <c>Fake/History/history.json</c>, read through the same parser as the updates. Another channel is not visible to the bot.
/// </summary>
internal sealed class FakeHistorySource(TimeProvider time) : IHistorySource
{
    /// <summary>The recording whose posts are the history.</summary>
    public const string Recording = "history";

    private readonly Lazy<IReadOnlyList<TelegramMessageReceived>> _messages = new(() =>
        [.. TelegramScenario.LoadHistory(Recording).Events(time.GetUtcNow()).Select(e => e.Message).OfType<TelegramMessageReceived>()]);

    public Task<TelegramHistoryPage> ReadAsync(long channelId, int? beforeMessageId, int limit, CancellationToken ct)
    {
        if (channelId != TelegramScenario.ChannelId)
        {
            throw new TelegramHistoryRefusedException(TelegramHistoryFailure.NoAccess);
        }

        var (messages, next) = HistoryPages.Cut(_messages.Value, beforeMessageId, limit);
        return Task.FromResult(new TelegramHistoryPage(messages, next));
    }
}
