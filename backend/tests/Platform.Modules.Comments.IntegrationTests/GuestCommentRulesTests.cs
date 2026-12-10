using Platform.Telegram.Contracts;

namespace Platform.Modules.Comments.IntegrationTests;

/// <summary>E19-13 (FR-TG-6, ADR-0245): how a message of a discussion group becomes a guest comment.</summary>
public sealed class GuestCommentRulesTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);
    private static readonly TelegramChat _publicGroup = new(-1001000000201, TelegramChatKind.Group, "Сад: обсуждение", "sad_chat");
    private static readonly TelegramChat _privateGroup = new(-1001000000202, TelegramChatKind.Group, "Сад: свои", null);

    [Fact]
    public void OnlyTheAutomaticCopyOfAChannelPostOpensAThread()
    {
        var copy = Message(_publicGroup, 7) with { Forward = new TelegramForward(-1001000000200, 40, Automatic: true) };
        var forwarded = copy with { Forward = new TelegramForward(-1001000000200, 40, Automatic: false) };
        var inChannel = copy with { Chat = new TelegramChat(-1001000000200, TelegramChatKind.Channel, "Сад", null) };

        Assert.Equal(("-1001000000200", "40"), GuestCommentRules.CopiedPost(copy));
        Assert.Null(GuestCommentRules.CopiedPost(forwarded));
        Assert.Null(GuestCommentRules.CopiedPost(inChannel));
        Assert.Null(GuestCommentRules.CopiedPost(Message(_publicGroup, 8)));
    }

    [Fact]
    public void TheNameLeadsToTheProfileOrToTheMessage()
    {
        var known = Message(_publicGroup, 9) with { Sender = new TelegramSender(TelegramSenderKind.Person, 5, " Иван ", "ivan_sad") };
        var nameless = Message(_privateGroup, 10) with { Sender = new TelegramSender(TelegramSenderKind.Person, 6, "Пётр", null) };
        var blank = Message(_publicGroup, 11) with { Sender = new TelegramSender(TelegramSenderKind.Person, 7, " ", null) };
        var longName = Message(_publicGroup, 12) with { Sender = new TelegramSender(TelegramSenderKind.Person, 8, new string('я', 300), null) };

        Assert.Equal(new GuestAuthor("Иван", new Uri("https://t.me/ivan_sad")), GuestCommentRules.Author(known));
        Assert.Equal(new GuestAuthor("Пётр", new Uri("https://t.me/c/1000000202/10")), GuestCommentRules.Author(nameless));
        Assert.Equal(new Uri("https://t.me/sad_chat/11"), GuestCommentRules.Author(blank).Url);
        Assert.False(string.IsNullOrWhiteSpace(GuestCommentRules.Author(blank).Name));
        Assert.Equal(CommentRules.MaxGuestNameLength, GuestCommentRules.Author(longName).Name.Length);
    }

    [Fact]
    public void AMessageWithoutTextIsNotCarriedAndALongOneIsCut()
    {
        var sticker = Message(_publicGroup, 13) with { Text = "  ", Media = new TelegramMedia("sticker", "f", "u") };
        var longText = Message(_publicGroup, 14) with { Text = new string('а', CommentRules.MaxTextLength + 10) };

        Assert.Null(GuestCommentRules.Text(sticker));
        Assert.Equal(CommentRules.MaxTextLength, GuestCommentRules.Text(longText)!.Length);
        Assert.Equal("Привет", GuestCommentRules.Text(Message(_publicGroup, 15) with { Text = " Привет \n" }));
    }

    [Fact]
    public void TheAntispamSeesTheLinksOfTheText()
    {
        var message = Message(_publicGroup, 16) with
        {
            Text = "Смотрите example.com и вот тут",
            Entities =
            [
                new TelegramTextEntity("url", 9, 11),
                new TelegramTextEntity("text_link", 25, 3, Url: "https://spam.example/"),
                new TelegramTextEntity("bold", 0, 8),
                new TelegramTextEntity("url", 100, 5),
            ],
        };

        Assert.Equal(["example.com", "https://spam.example/"], GuestCommentRules.Links(message));
    }

    private static TelegramMessageReceived Message(TelegramChat chat, int id) => new()
    {
        UpdateId = id,
        ReceivedAt = _now,
        Chat = chat,
        MessageId = id,
        SentAt = _now,
        Text = "Текст",
    };
}
