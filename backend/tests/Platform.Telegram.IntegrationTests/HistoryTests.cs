using Platform.Telegram.Contracts;
using Platform.Telegram.Gateway.Fake;
using Platform.Telegram.Gateway.History;

namespace Platform.Telegram.IntegrationTests;

/// <summary>
/// E19-07 (ADR-0241): the gateway's side of reading a channel's history — pages newest first that do not cut an album,
/// the recorded history of the fake channel read through the same parser as the updates, and the answer of a gateway
/// with no way to read history yet.
/// </summary>
public sealed class HistoryTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void APageGoesNewestFirstAndDoesNotCutAnAlbum()
    {
        TelegramMessageReceived[] messages = [Message(1), Message(2, "a"), Message(3, "a"), Message(4, "a"), Message(5)];

        var (first, next) = HistoryPages.Cut(messages, null, 2);
        Assert.Equal([5, 4, 3, 2], first.Select(m => m.MessageId));
        Assert.Equal(2, next);

        var (last, end) = HistoryPages.Cut(messages, next, 2);
        Assert.Equal([1], last.Select(m => m.MessageId));
        Assert.Null(end);
    }

    [Fact]
    public async Task TheFakeChannelHasARecordedHistory()
    {
        var source = new FakeHistorySource(TimeProvider.System);

        var all = new List<TelegramMessageReceived>();
        int? before = null;
        do
        {
            var page = await source.ReadAsync(TelegramScenario.ChannelId, before, 3, Ct);
            Assert.NotEmpty(page.Messages);
            all.AddRange(page.Messages);
            before = page.NextBeforeMessageId;
        }
        while (before is not null);

        Assert.Equal([107, 106, 105, 104, 103, 102, 101], all.Select(m => m.MessageId));
        Assert.Equal("13600000000000001", all.Single(m => m.MessageId == 102).AlbumId);
        Assert.False(all.Single(m => m.MessageId == 104).Forward!.Automatic);
        Assert.NotNull(all.Single(m => m.MessageId == 106).Poll);
        var refused = await Assert.ThrowsAsync<TelegramHistoryRefusedException>(() => source.ReadAsync(-100123, null, 3, Ct));
        Assert.Equal(TelegramHistoryFailure.NoAccess, refused.Failure);
    }

    [Fact]
    public async Task AGatewayWithoutAWayToReadHistorySaysSo()
    {
        var refused = await Assert.ThrowsAsync<TelegramHistoryRefusedException>(
            () => new UnavailableHistorySource().ReadAsync(TelegramScenario.ChannelId, null, 50, Ct));

        Assert.Equal(TelegramHistoryFailure.Unavailable, refused.Failure);
    }

    private static TelegramMessageReceived Message(int id, string? album = null) => new()
    {
        UpdateId = 0,
        ReceivedAt = DateTimeOffset.UnixEpoch,
        Chat = new TelegramChat(TelegramScenario.ChannelId, TelegramChatKind.Channel, "Канал", null),
        MessageId = id,
        SentAt = DateTimeOffset.UnixEpoch,
        AlbumId = album,
    };
}
