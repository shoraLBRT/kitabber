using System.Text.Json;
using Platform.Modules.Editor.Blocks;
using Platform.Telegram.Contracts;
using Platform.Telegram.Conversion;

namespace Platform.Telegram.IntegrationTests.Conversion;

/// <summary>
/// E19-08 (ADR-0253): <c>result.json</c> of a Telegram Desktop export becomes the messages of the gateway's contract, and
/// those go through the same converter (<see cref="TelegramPostConverter"/>) into posts the Editor accepts.
/// </summary>
public sealed class TelegramDesktopExportTests
{
    private const string _export = """
        {
          "name": "Записки садовника",
          "type": "public_channel",
          "id": 1000000077,
          "messages": [
            { "id": 1, "type": "service", "date_unixtime": "1709200000", "action": "create_channel" },
            {
              "id": 10, "type": "message", "date": "2024-03-01T12:00:00", "date_unixtime": "1709294400",
              "edited_unixtime": "1709298000",
              "text": [{ "type": "bold", "text": "Весенняя обрезка" }, "\nРежем 🌱 ", { "type": "text_link", "text": "так", "href": "https://example.org/" }],
              "text_entities": [
                { "type": "bold", "text": "Весенняя обрезка" },
                { "type": "plain", "text": "\nРежем 🌱 " },
                { "type": "text_link", "text": "так", "href": "https://example.org/" },
                { "type": "plain", "text": " " },
                { "type": "link", "text": "https://example.org/a" },
                { "type": "plain", "text": "\n" },
                { "type": "pre", "text": "var x = 1;", "language": "csharp" },
                { "type": "blockquote", "text": "Цитата", "collapsed": true }
              ]
            },
            {
              "id": 11, "type": "message", "date_unixtime": "1709298000", "text": "Тюльпаны", "text_entities": [{ "type": "plain", "text": "Тюльпаны" }],
              "photo": "photos/photo_1@01-03-2024.jpg", "photo_file_size": 1234, "width": 800, "height": 600
            },
            { "id": 12, "type": "message", "date_unixtime": "1709298000", "text": "", "text_entities": [], "photo": "photos/photo_2@01-03-2024.jpg", "width": 600, "height": 800 },
            {
              "id": 13, "type": "message", "date_unixtime": "1709298000", "text": "", "text_entities": [],
              "file": "(File not included. Change data exporting settings to download.)", "media_type": "video_file",
              "mime_type": "video/mp4", "duration_seconds": 12, "file_size": 99999999
            },
            {
              "id": 14, "type": "message", "date_unixtime": "1709301600", "forwarded_from": "Соседи", "forwarded_from_id": "channel1999999999",
              "text": "Репост", "text_entities": [{ "type": "plain", "text": "Репост" }]
            },
            {
              "id": 15, "type": "message", "date_unixtime": "1709305200", "text": "", "text_entities": [],
              "poll": { "question": "Что сажаем?", "closed": false, "total_voters": 3, "answers": [{ "text": "Чеснок", "voters": 2 }, { "text": "Лук", "voters": 1 }] }
            },
            {
              "id": 16, "type": "message", "date_unixtime": "1709308800", "text": "", "text_entities": [],
              "file": "files/../../secret.txt", "file_name": "secret.txt"
            },
            { "id": 17, "type": "message", "date_unixtime": "1709312400", "text": "", "text_entities": [], "location_information": { "latitude": 1, "longitude": 2 } }
          ]
        }
        """;

    private readonly BlockDocumentValidator _validator = new(BlockSchemas.All(new InlineHtml()));

    [Fact]
    public void TheMessagesOfAChannelExportAreTheGatewaysOnes()
    {
        var export = Read(_export)!;

        Assert.Equal(-1001000000077, export.ChannelId);
        Assert.Equal("Записки садовника", export.Title);
        // The service message is no post.
        Assert.Equal([10, 11, 12, 13, 14, 15, 16, 17], export.Messages.Select(m => m.MessageId));
        Assert.All(export.Messages, m => Assert.Equal((-1001000000077, TelegramChatKind.Channel), (m.Chat.Id, m.Chat.Kind)));

        var titled = export.Messages[0];
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1709294400), titled.SentAt);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1709298000), titled.EditedAt);
        Assert.Equal("Весенняя обрезка\nРежем 🌱 так https://example.org/a\nvar x = 1;Цитата", titled.Text);
        // Offsets and lengths count UTF-16 units, as the Bot API does: the emoji is two.
        Assert.Equal(
            [
                new TelegramTextEntity("bold", 0, 16),
                new TelegramTextEntity("text_link", 26, 3, "https://example.org/"),
                new TelegramTextEntity("url", 30, 21),
                new TelegramTextEntity("pre", 52, 10, Language: "csharp"),
                new TelegramTextEntity("expandable_blockquote", 62, 6),
            ],
            titled.Entities);
        Assert.Equal("так", titled.Text.Substring(26, 3));
    }

    [Fact]
    public void AnAlbumIsGuessedAndAFileTheExportLacksHasNoPath()
    {
        var export = Read(_export)!;
        var album = export.Messages.Where(m => m.MessageId is 11 or 12 or 13).ToList();

        // Neighbouring numbers sent in one second make one album (ADR-0003, Ф16).
        Assert.All(album, m => Assert.Equal("tdx:11", m.AlbumId));
        Assert.Equal(
            new TelegramMedia("photo", "photos/photo_1@01-03-2024.jpg", "tdx:-1001000000077:11")
            {
                Size = 1234,
                Width = 800,
                Height = 600,
                FileName = "photo_1@01-03-2024.jpg",
            },
            album[0].Media);
        var video = album[2].Media!;
        Assert.Equal(("video", string.Empty, 12, "video/mp4"), (video.Kind, video.FileId, video.DurationSeconds, video.MimeType));
        // A path out of the export is never a path.
        Assert.Equal(string.Empty, export.Messages.Single(m => m.MessageId == 16).Media!.FileId);
        Assert.Null(export.Messages.Single(m => m.MessageId == 15).AlbumId);
    }

    [Fact]
    public void RepostsPollsAndOtherContentAreTold()
    {
        var export = Read(_export)!;

        Assert.Equal(new TelegramForward(-1001999999999, null, false), export.Messages.Single(m => m.MessageId == 14).Forward);
        Assert.Equal(
            new TelegramPoll("Что сажаем?", ["Чеснок", "Лук"], true, false),
            export.Messages.Single(m => m.MessageId == 15).Poll,
            new PollComparer());
        Assert.Equal(["location"], export.Messages.Single(m => m.MessageId == 17).OtherContent);
    }

    [Fact]
    public void TheExportGoesThroughTheSameConverterIntoValidPosts()
    {
        var export = Read(_export)!;
        var stored = new Dictionary<string, TelegramStoredMedia>(StringComparer.Ordinal)
        {
            ["tdx:-1001000000077:11"] = new(Guid.NewGuid(), 1234),
            ["tdx:-1001000000077:12"] = new(Guid.NewGuid(), 2345),
        };

        foreach (var post in export.Messages.GroupBy(m => m.AlbumId ?? m.MessageId.ToString(System.Globalization.CultureInfo.InvariantCulture)))
        {
            var content = TelegramPostConverter.Convert([.. post], stored);
            var result = _validator.Validate(JsonSerializer.SerializeToElement(content.Document));
            Assert.True(result.IsValid, $"The post of {post.Key} is not valid");
        }

        var titled = TelegramPostConverter.Convert([export.Messages[0]], stored);
        Assert.Equal("Весенняя обрезка", titled.Title);
        var gallery = TelegramPostConverter.Convert([.. export.Messages.Where(m => m.AlbumId == "tdx:11")], stored);
        var json = JsonSerializer.Serialize(gallery.Document);
        // Both photos of the guessed album are one gallery.
        Assert.Contains("gallery", json, StringComparison.Ordinal);
        Assert.All(stored.Values, s => Assert.Contains(s.MediaId.ToString(), json, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("""{ "type": "private_supergroup", "id": 1, "messages": [] }""")]
    [InlineData("""{ "type": "personal_chat", "id": 1, "messages": [] }""")]
    [InlineData("""{ "about": "the whole account", "chats": { "list": [] } }""")]
    [InlineData("""{ "type": "public_channel", "messages": [] }""")]
    [InlineData("""[]""")]
    public void AnythingButTheExportOfOneChannelIsNoExport(string json) => Assert.Null(Read(json));

    [Theory]
    [InlineData("photos/a.jpg", true)]
    [InlineData("files/doc 1.pdf", true)]
    [InlineData("../a.jpg", false)]
    [InlineData("photos/../../a.jpg", false)]
    [InlineData("/etc/passwd", false)]
    [InlineData("C:/Windows/a.jpg", false)]
    [InlineData("photos\\a.jpg", false)]
    [InlineData("photos//a.jpg", false)]
    [InlineData("", false)]
    public void OnlyAPlainPathInsideTheExportIsOpened(string path, bool safe) =>
        Assert.Equal(safe, TelegramDesktopExport.IsSafePath(path));

    private static TelegramExport? Read(string json)
    {
        using var document = JsonDocument.Parse(json);
        return TelegramDesktopExport.Read(document.RootElement);
    }

    private sealed class PollComparer : IEqualityComparer<TelegramPoll?>
    {
        public bool Equals(TelegramPoll? x, TelegramPoll? y) =>
            x is not null && y is not null && x.Question == y.Question && x.Options.SequenceEqual(y.Options)
            && x.Anonymous == y.Anonymous && x.Multiple == y.Multiple;

        public int GetHashCode(TelegramPoll? obj) => obj?.Question.GetHashCode(StringComparison.Ordinal) ?? 0;
    }
}
