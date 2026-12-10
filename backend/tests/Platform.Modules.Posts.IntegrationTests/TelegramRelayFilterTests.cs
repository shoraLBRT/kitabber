using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Posts.Telegram;
using Platform.Telegram.Contracts;

namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>
/// E19-16 (FR-TG-7, ADR-0249): the filter of a channel's new posts — a hashtag as Telegram marks it, the kind of the post
/// and the length of its text; a freshly linked channel lets every post through.
/// </summary>
public sealed class TelegramRelayFilterTests
{
    private static readonly TelegramChat _chat = new(-1001000000079, TelegramChatKind.Channel, "Канал", null);

    [Fact]
    public void AFreshChannelLetsEveryPostThrough()
    {
        Assert.True(TelegramRelayRules.Passes([Message(string.Empty) with { Media = File("sticker") }], ChannelFilter.None));
        Assert.True(TelegramRelayRules.Passes([Message("Коротко.")], ChannelFilter.None));
    }

    [Theory]
    [InlineData("Сегодня #сад и полив", true)]
    [InlineData("#САД в начале", true)]
    [InlineData("в конце #Сад", true)]
    [InlineData("другой тег #садовник", false)]
    [InlineData("слово#сад внутри слова", false)]
    [InlineData("без тега сад", false)]
    public void TheHashtagMustBeInTheText(string text, bool passes)
    {
        var filter = ChannelFilter.None with { Hashtag = "сад" };

        Assert.Equal(passes, TelegramRelayRules.Passes([Message(text)], filter));
    }

    [Fact]
    public void TheHashtagMayBeInTheCaptionOfAnyPartOfAnAlbum()
    {
        var filter = ChannelFilter.None with { Hashtag = "tulips" };
        TelegramMessageReceived[] album = [Message(string.Empty) with { Media = File("photo") }, Message("#tulips") with { Media = File("photo") }];

        Assert.True(TelegramRelayRules.Passes(album, filter));
    }

    [Fact]
    public void ThePostIsOfOneKind()
    {
        Assert.Equal(ChannelContentKinds.Text, TelegramRelayRules.KindOf([Message("Текст")]));
        Assert.Equal(ChannelContentKinds.Photo, TelegramRelayRules.KindOf([Message("Фото") with { Media = File("photo") }]));
        Assert.Equal(
            ChannelContentKinds.Video,
            TelegramRelayRules.KindOf([Message(string.Empty) with { Media = File("photo") }, Message(string.Empty) with { Media = File("video") }]));
        Assert.Equal(ChannelContentKinds.Video, TelegramRelayRules.KindOf([Message(string.Empty) with { Media = File("animation") }]));
        Assert.Equal(ChannelContentKinds.File, TelegramRelayRules.KindOf([Message(string.Empty) with { Media = File("document") }]));
        Assert.Equal(
            ChannelContentKinds.Poll,
            TelegramRelayRules.KindOf([Message(string.Empty) with { Poll = new TelegramPoll("Что сажаем?", ["Лук", "Чеснок"], true, false) }]));
    }

    [Fact]
    public void OnlyTheChosenKindsPass()
    {
        var filter = ChannelFilter.None with { Kinds = ChannelContentKinds.Text | ChannelContentKinds.Photo };

        Assert.True(TelegramRelayRules.Passes([Message("Текст")], filter));
        Assert.True(TelegramRelayRules.Passes([Message("Фото") with { Media = File("photo") }], filter));
        Assert.False(TelegramRelayRules.Passes([Message("Видео") with { Media = File("video") }], filter));
        Assert.False(TelegramRelayRules.Passes([Message("Файл") with { Media = File("document") }], filter));
    }

    [Fact]
    public void TheTextMustBeLongEnoughBlockMarkupIncluded()
    {
        var filter = ChannelFilter.None with { MinLength = 10 };
        var rich = new TelegramRichMessage(
        [
            new TelegramRichBlock("heading") { Text = new TelegramRichText("Грядки", []) },
            new TelegramRichBlock("paragraph") { Text = new TelegramRichText("Высокие и тёплые.", []) },
        ]);

        Assert.False(TelegramRelayRules.Passes([Message("  Коротко  ")], filter));
        Assert.True(TelegramRelayRules.Passes([Message("Достаточно длинно")], filter));
        Assert.False(TelegramRelayRules.Passes([Message(string.Empty) with { Media = File("photo") }], filter));
        Assert.True(TelegramRelayRules.Passes([Message(string.Empty) with { RichMessage = rich }], filter));
    }

    private static TelegramMessageReceived Message(string text) => new()
    {
        UpdateId = 1,
        ReceivedAt = DateTimeOffset.UnixEpoch,
        Chat = _chat,
        MessageId = 1,
        SentAt = DateTimeOffset.UnixEpoch,
        Text = text,
    };

    private static TelegramMedia File(string kind) => new(kind, "file-" + kind, "unique-" + kind);
}
