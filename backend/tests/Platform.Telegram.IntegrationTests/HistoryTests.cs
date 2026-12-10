using Platform.Telegram.Contracts;
using Platform.Telegram.Gateway.Fake;
using Platform.Telegram.Gateway.History;

namespace Platform.Telegram.IntegrationTests;

/// <summary>
/// E19-07 (ADR-0241): the gateway's side of reading a channel's history — pages newest first that do not cut an album,
/// the recorded history of the fake channel read through the same parser as the updates, and the answer of a gateway
/// with no way to read history yet. E19-15 (ADR-0255): the comments under a past post — its copy in the discussion group
/// and the replies in its thread, oldest first, page by page — and the same honest refusal without a way to read them.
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
        var noComments = await Assert.ThrowsAsync<TelegramHistoryRefusedException>(
            () => new UnavailableHistorySource().ReadCommentsAsync(TelegramScenario.ChannelId, 101, null, 50, Ct));
        Assert.Equal(TelegramHistoryFailure.Unavailable, noComments.Failure);
    }

    [Fact]
    public void CommentsGoOldestFirstFromTheCopyOfTheirPost()
    {
        TelegramMessageReceived[] group =
        [
            Copy(10, post: 5), Reply(13, thread: 10), Reply(11, thread: 10), Reply(12, thread: 10),
            Copy(20, post: 6), Reply(21, thread: 20),
        ];

        var (copy, first, next) = HistoryPages.CutComments(group, TelegramScenario.ChannelId, 5, null, 2);
        Assert.Equal(10, copy!.MessageId);
        Assert.Equal([11, 12], first.Select(m => m.MessageId));
        Assert.Equal(12, next);

        var (_, last, end) = HistoryPages.CutComments(group, TelegramScenario.ChannelId, 5, next, 2);
        Assert.Equal([13], last.Select(m => m.MessageId));
        Assert.Null(end);

        // A post without a copy in the group has no comments to read; another channel's copy is not its.
        Assert.Equal((null, 0, null), Shape(HistoryPages.CutComments(group, TelegramScenario.ChannelId, 7, null, 2)));
        Assert.Equal((null, 0, null), Shape(HistoryPages.CutComments(group, -100999, 5, null, 2)));

        static (int?, int, int?) Shape((TelegramMessageReceived? Copy, IReadOnlyList<TelegramMessageReceived> Messages, int? Next) page) =>
            (page.Copy?.MessageId, page.Messages.Count, page.Next);
    }

    [Fact]
    public async Task TheFakeChannelHasRecordedComments()
    {
        var source = new FakeHistorySource(TimeProvider.System);

        var page = await source.ReadCommentsAsync(TelegramScenario.ChannelId, 101, null, 50, Ct);

        Assert.Equal((301, true, 101), (page.Copy!.MessageId, page.Copy.Forward!.Automatic, page.Copy.Forward.MessageId));
        Assert.Equal([302, 303, 304], page.Messages.Select(m => m.MessageId));
        Assert.All(page.Messages, m => Assert.Equal((TelegramScenario.GroupId, (int?)301), (m.Chat.Id, m.ThreadId)));
        Assert.Equal(302, page.Messages.Single(m => m.MessageId == 303).ReplyToMessageId);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1735703600), page.Messages[0].SentAt);
        Assert.Null(page.NextAfterMessageId);
        var none = await source.ReadCommentsAsync(TelegramScenario.ChannelId, 106, null, 50, Ct);
        Assert.Equal((null, 0), (none.Copy, none.Messages.Count));
        var refused = await Assert.ThrowsAsync<TelegramHistoryRefusedException>(
            () => source.ReadCommentsAsync(-100123, 101, null, 50, Ct));
        Assert.Equal(TelegramHistoryFailure.NoAccess, refused.Failure);
    }

    private static TelegramMessageReceived Copy(int id, int post) => GroupMessage(id) with
    {
        Forward = new TelegramForward(TelegramScenario.ChannelId, post, Automatic: true),
    };

    private static TelegramMessageReceived Reply(int id, int thread) => GroupMessage(id) with
    {
        ThreadId = thread,
        ReplyToMessageId = thread,
        Sender = new TelegramSender(TelegramSenderKind.Person, 7, "Гость", null),
    };

    private static TelegramMessageReceived GroupMessage(int id) => new()
    {
        UpdateId = 0,
        ReceivedAt = DateTimeOffset.UnixEpoch,
        Chat = new TelegramChat(TelegramScenario.GroupId, TelegramChatKind.Group, "Обсуждение", null),
        MessageId = id,
        SentAt = DateTimeOffset.UnixEpoch,
    };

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
