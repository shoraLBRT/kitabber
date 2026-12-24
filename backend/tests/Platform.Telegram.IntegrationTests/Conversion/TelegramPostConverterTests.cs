using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Platform.Modules.Editor.Blocks;
using Platform.Telegram.Contracts;
using Platform.Telegram.Conversion;
using Platform.Telegram.Gateway.BotApi;
using Platform.Telegram.Gateway.Fake;
using Platform.Testing.Time;

namespace Platform.Telegram.IntegrationTests.Conversion;

/// <summary>
/// The converter of a channel's message into a post (E19-05, ADR-0239). The reference messages are in
/// <c>Conversion/Cases/*.json</c> with the post each must give (<c>expected</c>): a snapshot, which
/// <c>TELEGRAM_SNAPSHOTS=update</c> writes anew for review. Every post must pass the Editor's validator as it is.
/// </summary>
public sealed class TelegramPostConverterTests
{
    private const string _snapshotsVariable = "TELEGRAM_SNAPSHOTS";

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly JsonSerializerOptions _written = new(_json)
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly BlockDocumentValidator _validator = new(BlockSchemas.All(new InlineHtml()));

    public static TheoryData<string> Cases() =>
        [.. Directory.GetFiles(CasesDirectory(), "*.json").Select(f => Path.GetFileNameWithoutExtension(f)!).Order()];

    [Theory]
    [MemberData(nameof(Cases))]
    public void AReferenceMessageBecomesTheExpectedPost(string name)
    {
        var file = Path.Combine(CasesDirectory(), name + ".json");
        var reference = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
        // A case gives the contract's messages, or the Bot API's updates read by the gateway's own reader.
        var messages = reference["updates"] is JsonArray updates
            ? updates.Select(u => BotApiUpdateReader.Read(JsonSerializer.SerializeToElement(u), TestClock.Start))
                .Select(u => (TelegramMessageReceived)u.Event!.Message).ToList()
            : reference["messages"].Deserialize<List<TelegramMessageReceived>>(_json)!;
        var stored = reference["stored"].Deserialize<Dictionary<string, TelegramStoredMedia>>(_json)!;

        var post = TelegramPostConverter.Convert(messages, stored);

        var actual = JsonSerializer.SerializeToNode(post, _json)!;
        var validated = _validator.Validate(JsonSerializer.SerializeToElement(post.Document));
        Assert.True(validated.IsValid, string.Join("; ", validated.Errors));
        Assert.True(_validator.HasContent(validated.Document!));
        if (Environment.GetEnvironmentVariable(_snapshotsVariable) == "update")
        {
            reference["expected"] = actual.DeepClone();
            File.WriteAllText(Path.Combine(SourceCasesDirectory(), name + ".json"), reference.ToJsonString(_written) + "\n");
            return;
        }

        Assert.True(
            JsonNode.DeepEquals(reference["expected"], actual),
            $"The post of '{name}' differs from the snapshot:\n{actual.ToJsonString(_written)}");
    }

    [Fact]
    public void TheAlbumOfTheFakeChannelBecomesAGalleryWithItsCaption()
    {
        var parts = TelegramScenario.Load("album").Events(TestClock.Start)
            .Select(e => e.Message).Cast<TelegramMessageReceived>().ToList();
        var toStore = TelegramPostConverter.MediaToStore(parts);
        var stored = toStore.ToDictionary(m => m.FileUniqueId, _ => new TelegramStoredMedia(Guid.CreateVersion7(), 180_000));

        var post = TelegramPostConverter.Convert(parts, stored);

        // The third photo is under a spoiler: it is not copied and stays in Telegram behind a link.
        Assert.Equal(["fixture-album1l", "fixture-album2l"], toStore.Select(m => m.FileUniqueId));
        var blocks = post.Document["blocks"]!.AsArray();
        Assert.Equal(["gallery", "paragraph", "callout"], blocks.Select(b => b!["type"]!.GetValue<string>()));
        Assert.Equal(
            [stored["fixture-album1l"].MediaId.ToString(), stored["fixture-album2l"].MediaId.ToString()],
            blocks[0]!["data"]!["items"]!.AsArray().Select(i => i!["media"]!.GetValue<string>()));
        Assert.Equal("<i>Три грядки</i>", blocks[1]!["data"]!["text"]!.GetValue<string>());
        Assert.Equal(
            "Не перенесено: фото под спойлером. <a href=\"https://t.me/sadovnik_fixture/120\">Открыть оригинал в Telegram</a>",
            blocks[2]!["data"]!["text"]!.GetValue<string>());
        Assert.True(_validator.Validate(JsonSerializer.SerializeToElement(post.Document)).IsValid);
    }

    [Fact]
    public void TheFilesOfBlockMarkupAreCopiedExceptThoseUnderASpoiler()
    {
        var reference = JsonNode.Parse(File.ReadAllText(Path.Combine(CasesDirectory(), "rich-media.json")))!;
        var parts = reference["updates"]!.AsArray()
            .Select(u => (TelegramMessageReceived)BotApiUpdateReader.Read(JsonSerializer.SerializeToElement(u), TestClock.Start).Event!.Message)
            .ToList();

        var toStore = TelegramPostConverter.MediaToStore(parts);

        // The largest size of each photo; the hidden sixth photo stays in Telegram.
        Assert.Equal(
            ["rich-p1", "rich-p2", "rich-p3", "rich-p4", "rich-v1", "rich-p5", "rich-d1", "rich-a1"],
            toStore.Select(m => m.FileUniqueId));
        Assert.Equal(["photo", "video", "document", "voice"], toStore.Select(m => m.Kind).Distinct());
    }

    [Fact]
    public void BrokenBlockMarkupCostsItsPartsAndNeverTheMessage()
    {
        var update = JsonSerializer.SerializeToElement(JsonNode.Parse("""
            {
              "update_id": 1,
              "channel_post": {
                "message_id": 300,
                "chat": { "id": -1001000000001, "title": "Сад", "username": "sadovnik_fixture", "type": "channel" },
                "date": 1767258000,
                "rich_message": {
                  "blocks": [
                    { "type": "heading", "size": "big", "text": 42 },
                    { "type": "list", "items": "none" },
                    { "type": "table", "cells": [ [ { "text": { "type": "bold" }, "colspan": -3 } ] ] },
                    { "type": "photo", "photo": [] },
                    "not a block",
                    { "type": "paragraph", "text": [ { "type": "button", "button": { "text": "Кнопка" } }, { "type": "anchor", "name": "a" } ] }
                  ]
                }
              }
            }
            """));

        var read = BotApiUpdateReader.Read(update, TestClock.Start);
        var message = (TelegramMessageReceived)read.Event!.Message;
        var post = TelegramPostConverter.Convert([message], new Dictionary<string, TelegramStoredMedia>());

        Assert.Equal(5, message.RichMessage!.Blocks.Count);
        Assert.Equal(
            ["paragraph", "callout"], post.Document["blocks"]!.AsArray().Select(b => b!["type"]!.GetValue<string>()));
        Assert.Equal("Кнопка", Text(post, 0));
        Assert.Contains("фото", Text(post, 1), StringComparison.Ordinal);
        Assert.True(_validator.Validate(JsonSerializer.SerializeToElement(post.Document)).IsValid);
    }

    [Theory]
    [InlineData("Заголовок\nТекст", 9, "Заголовок")]
    [InlineData("  Заголовок   с  пробелами \nТекст", 26, "Заголовок с пробелами")]
    [InlineData("Заголовок", 9, null)] // nothing would stay under it
    [InlineData("Заголовок наполовину\nТекст", 9, null)] // only partly bold
    public void TheTitleIsAShortBoldFirstLine(string text, int bold, string? title)
    {
        var post = Convert(Message(text, new TelegramTextEntity("bold", 0, bold)));

        Assert.Equal(title, post.Title);
        Assert.NotEmpty(post.Document["blocks"]!.AsArray());
    }

    [Fact]
    public void ALongOrQuotedFirstLineStaysText()
    {
        var longLine = new string('щ', TelegramPostConverter.TitleMaxLength + 1);

        var tooLong = Convert(Message(longLine + "\nТекст", new TelegramTextEntity("bold", 0, longLine.Length)));
        var quoted = Convert(Message(
            "Цитата\nТекст", new TelegramTextEntity("bold", 0, 6), new TelegramTextEntity("blockquote", 0, 7)));

        Assert.Null(tooLong.Title);
        Assert.Equal($"<b>{longLine}</b><br>Текст", Text(tooLong, 0));
        Assert.Null(quoted.Title);
        Assert.Equal("quote", quoted.Document["blocks"]![0]!["type"]!.GetValue<string>());
    }

    [Fact]
    public void BrokenMarkupCostsItsFormattingAndNeverTheText()
    {
        var post = Convert(Message(
            "Текст с разметкой",
            new TelegramTextEntity("bold", -1, 3),
            new TelegramTextEntity("italic", 10, 100),
            new TelegramTextEntity("bold", 0, 0),
            new TelegramTextEntity("text_link", 0, 5, Url: "javascript:alert(1)")));

        Assert.Equal("<a href=\"javascript:alert(1)\">Текст</a> с разметкой", Text(post, 0));

        // The Editor's allow list drops the address it does not take and keeps the text.
        var cleaned = _validator.Validate(JsonSerializer.SerializeToElement(post.Document)).Document!;
        var html = cleaned["blocks"]![0]!["data"]!["text"]!.GetValue<string>();
        Assert.DoesNotContain("javascript", html, StringComparison.Ordinal);
        Assert.Contains("Текст</a> с разметкой", html, StringComparison.Ordinal);
    }

    [Fact]
    public void TheSameMessageAlwaysGivesTheSameDocument()
    {
        var message = Message("Абзац\n\nЕщё абзац", new TelegramTextEntity("italic", 0, 5));

        var first = Convert(message);
        var second = Convert(message with { UpdateId = 99, ReceivedAt = TestClock.Start.AddHours(1) });

        Assert.True(JsonNode.DeepEquals(first.Document, second.Document));
        Assert.Equal(["tg-1", "tg-2"], first.Document["blocks"]!.AsArray().Select(b => b!["id"]!.GetValue<string>()));
    }

    [Fact]
    public void FormulasOverTheLimitOfAPostAreLeftOutAndNamed()
    {
        var formula = new TelegramRichBlock("mathematical_expression")
        {
            Expression = new string('x', TelegramPostConverter.FormulaMaxLength),
        };
        var fit = TelegramPostConverter.FormulasMaxTotalLength / TelegramPostConverter.FormulaMaxLength;

        var post = Convert(Message(string.Empty) with { RichMessage = new([.. Enumerable.Repeat(formula, fit + 1)]) });

        var types = post.Document["blocks"]!.AsArray().Select(b => b!["type"]!.GetValue<string>()).ToList();
        Assert.Equal(fit, types.Count(t => t == "formula"));
        Assert.Contains("формула", Text(post, types.IndexOf("callout")), StringComparison.Ordinal);
        Assert.True(_validator.Validate(JsonSerializer.SerializeToElement(post.Document)).IsValid);
    }

    [Fact]
    public void TheLimitsAreThoseOfTheEditor()
    {
        Assert.Equal(BlockSchemas.GalleryMaxItems, TelegramPostConverter.GalleryMaxItems);
        Assert.Equal(BlockSchemas.PollMinOptions, TelegramPostConverter.PollMinOptions);
        Assert.Equal(BlockSchemas.PollMaxOptions, TelegramPostConverter.PollMaxOptions);
        Assert.Equal(BlockSchemas.PollQuestionMaxLength, TelegramPostConverter.PollQuestionMaxLength);
        Assert.Equal(BlockSchemas.PollOptionMaxLength, TelegramPostConverter.PollOptionMaxLength);
        Assert.Equal(BlockSchemas.CodeLanguages, TelegramPostConverter.CodeLanguages);
        Assert.Equal(BlockSchemas.FormulaMaxLength, TelegramPostConverter.FormulaMaxLength);
        Assert.Equal(FormulaBlocks.MaxCount, TelegramPostConverter.FormulasMaxCount);
        Assert.Equal(FormulaBlocks.MaxTotalLength, TelegramPostConverter.FormulasMaxTotalLength);
        Assert.Equal(BlockSchemas.TableMaxColumns, TelegramPostConverter.TableMaxColumns);
        Assert.Equal(BlockSchemas.TableMaxRows, TelegramPostConverter.TableMaxRows);
        Assert.Equal(BlockSchemas.TableMaxTextLength, TelegramPostConverter.TableMaxTextLength);
        Assert.Equal(BlockSchemas.ImageCaptionMaxLength, TelegramPostConverter.CaptionMaxLength);
        Assert.Equal(BlockSchemas.MaxListLevel, TelegramPostConverter.ListMaxLevel);
        Assert.Equal(TelegramPostConverter.DocumentVersion, _validator.CurrentVersion);
    }

    [Fact]
    public void AnOriginalLinkLeadsToThePublicOrThePrivateChannel()
    {
        Assert.Equal(
            "https://t.me/sadovnik_fixture/42",
            TelegramLinks.Message(new TelegramChat(-1001000000001, TelegramChatKind.Channel, "Сад", "@sadovnik_fixture"), 42).AbsoluteUri);
        Assert.Equal(
            "https://t.me/c/2000000002/42",
            TelegramLinks.Message(new TelegramChat(-1002000000002, TelegramChatKind.Channel, "Сад", null), 42).AbsoluteUri);
    }

    private static TelegramPostContent Convert(TelegramMessageReceived message) =>
        TelegramPostConverter.Convert([message], new Dictionary<string, TelegramStoredMedia>());

    private static string Text(TelegramPostContent post, int block) =>
        post.Document["blocks"]![block]!["data"]!["text"]!.GetValue<string>();

    private static TelegramMessageReceived Message(string text, params TelegramTextEntity[] entities) => new()
    {
        UpdateId = 1,
        ReceivedAt = TestClock.Start,
        Chat = new TelegramChat(-1001000000001, TelegramChatKind.Channel, "Записки садовника", "sadovnik_fixture"),
        MessageId = 100,
        SentAt = TestClock.Start,
        Text = text,
        Entities = entities,
    };

    private static string CasesDirectory() => Path.Combine(AppContext.BaseDirectory, "Conversion", "Cases");

    private static string SourceCasesDirectory([CallerFilePath] string source = "") =>
        Path.Combine(Path.GetDirectoryName(source)!, "Cases");
}
