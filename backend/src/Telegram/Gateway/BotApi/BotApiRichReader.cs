using System.Text;
using System.Text.Json;
using Platform.Telegram.Contracts;

namespace Platform.Telegram.Gateway.BotApi;

/// <summary>
/// Reads the block markup of a message (<c>RichMessage</c>, https://core.telegram.org/bots/api#richmessage) into the
/// contract (ADR-0246). The blocks keep the Bot API's names; the rich text becomes text with entities, as a message's.
/// A block of an unknown type keeps its name and nothing else, so the core can name it.
/// </summary>
internal static class BotApiRichReader
{
    // Deeper markup is not a message an author wrote; its rest is cut, and the core links to the original.
    private const int _maxDepth = 16;

    // Rich text types that are formatting over a text, by the name of the message entity that does the same.
    private static readonly Dictionary<string, string> _formatting = new(StringComparer.Ordinal)
    {
        ["bold"] = "bold",
        ["italic"] = "italic",
        ["underline"] = "underline",
        ["strikethrough"] = "strikethrough",
        ["spoiler"] = "spoiler",
        ["code"] = "code",
        ["hashtag"] = "hashtag",
        ["cashtag"] = "cashtag",
        ["bot_command"] = "bot_command",
    };

    public static TelegramRichMessage Read(JsonElement json) => new(
        Blocks(json, "blocks", 0),
        json.TryGetProperty("is_rtl", out var rtl) && rtl.ValueKind == JsonValueKind.True);

    private static IReadOnlyList<TelegramRichBlock> Blocks(JsonElement parent, string name, int depth) =>
        depth < _maxDepth && parent.TryGetProperty(name, out var blocks) && blocks.ValueKind == JsonValueKind.Array
            ? [.. blocks.EnumerateArray().Where(b => b.ValueKind == JsonValueKind.Object).Select(b => Block(b, depth))]
            : [];

    private static TelegramRichBlock Block(JsonElement json, int depth)
    {
        var type = String(json, "type") ?? string.Empty;
        var block = new TelegramRichBlock(type);
        return type switch
        {
            "paragraph" or "footer" => block with { Text = Text(json, "text") },
            "heading" => block with { Text = Text(json, "text"), Size = Integer(json, "size") },
            "pre" => block with { Text = Text(json, "text"), Language = String(json, "language") },
            "pullquote" => block with { Text = Text(json, "text"), Credit = Text(json, "credit") },
            "mathematical_expression" => block with { Expression = String(json, "expression") },
            "blockquote" or "expandable_blockquote" =>
                block with { Blocks = Blocks(json, "blocks", depth + 1), Credit = Text(json, "credit") },
            "collage" or "slideshow" =>
                block with { Blocks = Blocks(json, "blocks", depth + 1), Caption = Caption(json, out var credit), Credit = credit },
            "details" => block with { Text = Text(json, "summary"), Blocks = Blocks(json, "blocks", depth + 1) },
            "list" => block with { Items = Items(json, depth + 1) },
            "table" => block with { Rows = Rows(json), Caption = Text(json, "caption") },
            "photo" or "video" or "animation" or "audio" or "voice_note" or "document" =>
                block with { Media = Media(json, type), Caption = Caption(json, out var fileCredit), Credit = fileCredit },
            "map" => block with { Caption = Caption(json, out var mapCredit), Credit = mapCredit },
            _ => block,
        };
    }

    private static IReadOnlyList<TelegramRichListItem> Items(JsonElement json, int depth)
    {
        if (depth >= _maxDepth || !json.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return
        [
            .. items.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Object).Select(item => new TelegramRichListItem(
                String(item, "label") ?? string.Empty,
                Blocks(item, "blocks", depth),
                String(item, "type"),
                item.TryGetProperty("has_checkbox", out var box) && box.ValueKind == JsonValueKind.True
                    ? item.TryGetProperty("is_checked", out var tick) && tick.ValueKind == JsonValueKind.True
                    : null)),
        ];
    }

    private static IReadOnlyList<IReadOnlyList<TelegramRichTableCell>> Rows(JsonElement json)
    {
        if (!json.TryGetProperty("cells", out var rows) || rows.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return
        [
            .. rows.EnumerateArray().Where(r => r.ValueKind == JsonValueKind.Array).Select(row => (IReadOnlyList<TelegramRichTableCell>)
            [
                .. row.EnumerateArray().Where(c => c.ValueKind == JsonValueKind.Object).Select(cell => new TelegramRichTableCell(
                    Text(cell, "text") ?? TelegramRichText.Empty,
                    cell.TryGetProperty("is_header", out var header) && header.ValueKind == JsonValueKind.True,
                    Math.Max(1, Integer(cell, "colspan") ?? 1))),
            ]),
        ];
    }

    // RichBlockCaption: the text and whom it credits.
    private static TelegramRichText? Caption(JsonElement json, out TelegramRichText? credit)
    {
        credit = null;
        if (!json.TryGetProperty("caption", out var caption) || caption.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        credit = Text(caption, "credit");
        return Text(caption, "text");
    }

    private static TelegramMedia? Media(JsonElement json, string type)
    {
        var (field, kind) = type == "voice_note" ? ("voice_note", "voice") : (type, type);
        if (!json.TryGetProperty(field, out var value))
        {
            return null;
        }

        var file = type == "photo"
            ? value.Deserialize<ApiFile[]>(BotApiJson.Options)?.MaxBy(size => (long)(size.Width ?? 0) * (size.Height ?? 0))
            : value.Deserialize<ApiFile>(BotApiJson.Options);
        return file is null
            ? null
            : new TelegramMedia(kind, file.FileId, file.FileUniqueId)
            {
                Size = file.FileSize,
                MimeType = file.MimeType,
                FileName = file.FileName,
                Width = file.Width,
                Height = file.Height,
                DurationSeconds = file.Duration,
                Spoiler = json.TryGetProperty("has_spoiler", out var spoiler) && spoiler.ValueKind == JsonValueKind.True,
            };
    }

    private static TelegramRichText? Text(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var json) || json.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        var text = new StringBuilder();
        var entities = new List<TelegramTextEntity>();
        AppendText(json, text, entities, 0);
        return new TelegramRichText(text.ToString(), entities);
    }

    // RichText is a string, an array of RichText, or an object of a type; an unknown type gives what text it has.
    private static void AppendText(JsonElement json, StringBuilder text, List<TelegramTextEntity> entities, int depth)
    {
        switch (json.ValueKind)
        {
            case JsonValueKind.String:
                text.Append(json.GetString());
                return;
            case JsonValueKind.Array when depth < _maxDepth:
                foreach (var part in json.EnumerateArray())
                {
                    AppendText(part, text, entities, depth + 1);
                }

                return;
            case JsonValueKind.Object when depth < _maxDepth:
                break;
            default:
                return;
        }

        var type = String(json, "type") ?? string.Empty;
        var start = text.Length;
        var position = entities.Count;
        if (json.TryGetProperty("text", out var inner))
        {
            AppendText(inner, text, entities, depth + 1);
        }
        else if (type == "button" && json.TryGetProperty("button", out var button)
            && button.ValueKind == JsonValueKind.Object && button.TryGetProperty("text", out var label))
        {
            // A button in a line reads as its label.
            AppendText(label, text, entities, depth + 1);
        }
        else
        {
            text.Append(type switch
            {
                "mathematical_expression" => String(json, "expression"),
                "custom_emoji" => String(json, "alternative_text"),
                _ => null,
            });
        }

        var length = text.Length - start;
        var entity = type switch
        {
            _ when length == 0 => null,
            "mathematical_expression" => new TelegramTextEntity("code", start, length),
            "url" => new TelegramTextEntity("text_link", start, length, String(json, "url")),
            "email_address" when String(json, "email_address") is { } address =>
                new TelegramTextEntity("text_link", start, length, "mailto:" + address),
            "mention" when String(json, "username") is { } username =>
                new TelegramTextEntity("text_link", start, length, "https://t.me/" + username.TrimStart('@')),
            _ when _formatting.TryGetValue(type, out var name) => new TelegramTextEntity(name, start, length),
            _ => null,
        };
        if (entity is not null)
        {
            // The outer markup goes first, as Telegram orders a message's entities.
            entities.Insert(position, entity);
        }
    }

    private static string? String(JsonElement json, string name) =>
        json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int? Integer(JsonElement json, string name) =>
        json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
            ? number
            : null;
}
