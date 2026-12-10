using Platform.Modules.Posts.Telegram;
using Platform.Telegram.Contracts;

namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>
/// E19-07 (FR-TG-2, FR-TG-3, ADR-0238, ADR-0241): which messages of a page make posts and which are left out — the
/// parts of an album are one post, an album at the old end of a page waits for the next page, reposts of other channels,
/// the post with the code of the link and empty messages are not carried; the progress of an import.
/// </summary>
public sealed class TelegramImportRulesTests
{
    private const long _channelId = -1001000000077;
    private static readonly string _channel = "-1001000000077";
    private static readonly TelegramChat _chat = new(_channelId, TelegramChatKind.Channel, "Канал", null);

    [Fact]
    public void TheMessagesOfAnAlbumAreOnePostAndThePostsGoOldestFirst()
    {
        var posts = TelegramImportRules.Posts([Message(5), Message(3, "a"), Message(4, "a"), Message(1)]);

        Assert.Equal([[1], [3, 4], [5]], posts.Select(p => p.Select(m => m.MessageId)));
    }

    [Fact]
    public void AnAlbumAtTheOldEndOfAPageIsLeftToTheNextPage()
    {
        var (posts, next) = TelegramImportRules.Page([Message(9), Message(8), Message(7, "a"), Message(6, "a")], next: 6);

        Assert.Equal([[8], [9]], posts.Select(p => p.Select(m => m.MessageId)));
        Assert.Equal(8, next);
    }

    [Fact]
    public void TheLastPageIsCarriedOverWhole()
    {
        var (posts, next) = TelegramImportRules.Page([Message(9), Message(7, "a"), Message(6, "a")], next: null);

        Assert.Equal(2, posts.Count);
        Assert.Null(next);
    }

    [Fact]
    public void AnAlbumThatIsTheWholePageIsCarriedOver()
    {
        var (posts, next) = TelegramImportRules.Page([Message(7, "a"), Message(6, "a")], next: 6);

        Assert.Single(posts);
        Assert.Equal(6, next);
    }

    [Fact]
    public void RepostsTheCodeOfTheLinkAndEmptyMessagesAreNotCarried()
    {
        Assert.Equal(
            TelegramImportReason.Repost,
            TelegramImportRules.Skipped([Message(1) with { Forward = new TelegramForward(-100999, 3, Automatic: false) }], _channel));
        Assert.Equal(
            TelegramImportReason.Repost,
            TelegramImportRules.Skipped([Message(1) with { Forward = new TelegramForward(null, null, Automatic: false) }], _channel));
        Assert.Equal(TelegramImportReason.LinkCode, TelegramImportRules.Skipped([Message(1) with { Text = " k7qd-3mzp-wx4h. " }], _channel));
        Assert.Equal(TelegramImportReason.Empty, TelegramImportRules.Skipped([Message(1) with { Text = " " }], _channel));
    }

    [Fact]
    public void APostThatOnlyMentionsACodeOrForwardsTheChannelItselfIsCarried()
    {
        Assert.Null(TelegramImportRules.Skipped([Message(1) with { Text = "Код K7QD-3MZP-WX4H больше не нужен" }], _channel));
        Assert.Null(TelegramImportRules.Skipped(
            [Message(1) with { Forward = new TelegramForward(_channelId, 3, Automatic: false) }], _channel));
        Assert.Null(TelegramImportRules.Skipped(
            [Message(1) with { Text = "K7QD-3MZP-WX4H", Media = new TelegramMedia("photo", "f", "u") }], _channel));

        // A message of block markup only has no text of its own and is still a post (ADR-0246).
        Assert.Null(TelegramImportRules.Skipped(
            [Message(1) with { Text = string.Empty, RichMessage = new TelegramRichMessage([new TelegramRichBlock("divider")]) }],
            _channel));
    }

    [Fact]
    public void RepostsAreCarriedWhenTheAuthorChoseThem()
    {
        // #660 (FR-TG-3: «по умолчанию не переносятся (настройка)»); the other rules stay.
        Assert.Null(TelegramImportRules.Skipped(
            [Message(1) with { Forward = new TelegramForward(-100999, 3, Automatic: false) }], _channel, includeReposts: true));
        Assert.Equal(
            TelegramImportReason.Empty, TelegramImportRules.Skipped([Message(1) with { Text = " " }], _channel, includeReposts: true));
    }

    [Fact]
    public void ThePeriodEndsTheImportAtTheFirstOlderPost()
    {
        var page = TelegramImportRules.Posts([Message(5), Message(6, "a"), Message(7, "a"), Message(8)]);

        // Message n is sent n minutes after the epoch: from minute 6 on, the album and post 8 stay, and nothing older is read.
        var (kept, next) = TelegramImportRules.InPeriod(page, 4, DateTimeOffset.UnixEpoch.AddMinutes(6));
        Assert.Equal([6, 8], kept.Select(p => p[0].MessageId));
        Assert.Null(next);

        // A page wholly in the period goes on to the next one; no period — the whole history.
        Assert.Equal((4, 4), (TelegramImportRules.InPeriod(page, 4, DateTimeOffset.UnixEpoch).Next, TelegramImportRules.InPeriod(page, 4, null).Next));
    }

    [Fact]
    public void TheProgressIsTheShareOfTheHistoryRead()
    {
        var now = DateTimeOffset.UnixEpoch;
        var import = TelegramImport.Start(Guid.NewGuid(), Guid.NewGuid(), _channel, TelegramImportChoices.Default, now);
        Assert.Null(import.Progress);

        import.Hold("[]", 400, 301, now);
        import.Advance(now);
        Assert.Equal(25, import.Progress);

        import.Hold("[]", 300, null, now);
        import.Advance(now);
        Assert.Equal((TelegramImportStatus.Finished, 100), (import.Status, import.Progress));
    }

    [Fact]
    public void APageSurvivesItsWayThroughTheDatabase()
    {
        var message = Message(3, "a") with
        {
            Entities = [new TelegramTextEntity("bold", 0, 4)],
            Media = new TelegramMedia("photo", "f", "u") { Size = 10 },
            Poll = new TelegramPoll("Q", ["A", "B"], true, false),
        };

        var back = Assert.Single(TelegramImportRules.Deserialize(TelegramImportRules.Serialize([message])));

        Assert.Equal(message with { Entities = back.Entities, OtherContent = back.OtherContent, Poll = back.Poll }, back);
        Assert.Equal(message.Entities, back.Entities);
        Assert.Equal(message.Poll.Options, back.Poll!.Options);
    }

    private static TelegramMessageReceived Message(int id, string? album = null) => new()
    {
        UpdateId = 0,
        ReceivedAt = DateTimeOffset.UnixEpoch,
        Chat = _chat,
        MessageId = id,
        SentAt = DateTimeOffset.UnixEpoch.AddMinutes(id),
        AlbumId = album,
        Text = $"Пост {id}",
    };
}
