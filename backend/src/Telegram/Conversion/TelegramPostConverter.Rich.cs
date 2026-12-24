using System.Text.Json.Nodes;
using Platform.Telegram.Contracts;

namespace Platform.Telegram.Conversion;

/// <summary>
/// The second input of the converter: the block markup of a message (<c>rich_message</c>, ADR-0246). Each block of
/// Telegram becomes the editor's block of the same sense; what the editor has no place for inside a quote, a list or a
/// collapsed part follows it as blocks of its own, and a block the editor cannot hold is named in the note.
/// </summary>
public static partial class TelegramPostConverter
{
    public const int FormulaMaxLength = 2000;

    /// <summary>The most formula blocks of a post and the longest their sources are together; the rest are left out.</summary>
    public const int FormulasMaxCount = 200;

    public const int FormulasMaxTotalLength = 20_000;

    public const int TableMaxColumns = 20;

    public const int TableMaxRows = 200;

    public const int TableMaxTextLength = 20_000;

    /// <summary>The longest caption of an image, a gallery, a video or an audio, in characters a reader sees.</summary>
    public const int CaptionMaxLength = 300;

    /// <summary>The deepest level of a list item: deeper items are put on it.</summary>
    public const int ListMaxLevel = 1;

    private static readonly Dictionary<string, string> _richNames = new(StringComparer.Ordinal)
    {
        ["mathematical_expression"] = "формула",
        ["table"] = "таблица",
        ["map"] = "карта",
        ["buttons"] = "кнопки",
    };

    // The files of the markup, nested ones among them, in their order.
    private static IEnumerable<TelegramMedia> RichMedia(IEnumerable<TelegramRichBlock> blocks) =>
        blocks.SelectMany(b => (b.Media is { } media ? [media] : Enumerable.Empty<TelegramMedia>())
            .Concat(RichMedia(b.Blocks))
            .Concat(RichMedia(b.Items.SelectMany(i => i.Blocks))));

    // A heading that opens the markup is the post's title on the same terms as a bold first line.
    private static (string? Title, int Skip) RichTitleOf(TelegramRichMessage rich)
    {
        if (rich.Blocks is not [{ Type: "heading", Text: { } heading }, ..])
        {
            return (null, 0);
        }

        var text = new TelegramText(heading.Text, heading.Entities);
        var line = string.Join(' ', text.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return line.Length is 0 or > TitleMaxLength || text.HasSpoilerIn(0, text.Value.Length) ? (null, 0) : (line, 1);
    }

    private static bool FitsFormula(Context context, string latex)
    {
        var sources = context.Blocks.Blocks
            .Where(b => b!["type"]!.GetValue<string>() == "formula")
            .Select(b => b!["data"]!["latex"]!.GetValue<string>().Length)
            .ToList();
        return sources.Count < FormulasMaxCount && sources.Sum() + latex.Length <= FormulasMaxTotalLength;
    }

    private static void AddRich(IEnumerable<TelegramRichBlock> blocks, Context context)
    {
        foreach (var block in blocks)
        {
            AddRichBlock(block, context);
        }
    }

    private static void AddRichBlock(TelegramRichBlock block, Context context)
    {
        switch (block.Type)
        {
            case "paragraph" or "footer":
                AddRichParagraph(block.Text, context.Blocks);
                break;
            case "heading":
                AddHeading(block, context.Blocks);
                break;
            case "pre" when block.Text is { } code:
                var source = code.Text.Replace("\r\n", "\n", StringComparison.Ordinal).Trim('\n').TrimEnd();
                if (source.Trim().Length > 0)
                {
                    context.Blocks.Add("code", new JsonObject { ["code"] = source, ["language"] = Language(block.Language) });
                }

                break;
            case "divider":
                context.Blocks.Add("delimiter", new JsonObject());
                break;
            case "mathematical_expression":
                var latex = block.Expression?.Trim() ?? string.Empty;
                if (latex.Length > FormulaMaxLength || !FitsFormula(context, latex))
                {
                    context.Missing.Add(_richNames[block.Type]);
                }
                else if (latex.Length > 0)
                {
                    context.Blocks.Add("formula", new JsonObject { ["latex"] = latex });
                }

                break;
            case "anchor":
                // A place to link to inside the message: the post has no such places.
                break;
            case "list":
                AddList(block, context);
                break;
            case "blockquote" or "expandable_blockquote":
                AddQuote(block.Blocks, block.Credit, context);
                break;
            case "pullquote":
                AddQuote([new TelegramRichBlock("paragraph") { Text = block.Text }], block.Credit, context);
                break;
            case "collage" or "slideshow":
                AddCollage(block, context);
                break;
            case "table":
                AddTable(block, context);
                break;
            case "details":
                AddDetails(block, context);
                break;
            case "photo" or "video" or "animation" or "audio" or "voice_note" or "document":
                AddRichFile(block, context);
                break;
            default:
                context.Missing.Add(_richNames.GetValueOrDefault(block.Type, $"блок «{block.Type}»"));

                // The caption of a map is text, and text is never lost.
                AddCaptionText(block, context.Blocks);
                break;
        }
    }

    private static void AddRichParagraph(TelegramRichText? rich, BlockList blocks)
    {
        if (Inline(rich) is { } text)
        {
            blocks.Add(text.Spoiler ? "spoiler" : "paragraph", new JsonObject { ["text"] = text.Html });
        }
    }

    // Telegram's sizes start at the largest; the post's own title is above, so the largest is the editor's H2.
    private static void AddHeading(TelegramRichBlock block, BlockList blocks)
    {
        if (Inline(block.Text) is not { } text)
        {
            return;
        }

        if (text.Spoiler)
        {
            blocks.Add("spoiler", new JsonObject { ["text"] = text.Html });
            return;
        }

        blocks.Add("header", new JsonObject { ["text"] = text.Html, ["level"] = block.Size is null or <= 2 ? 2 : 3 });
    }

    // A quote holds one text: its paragraphs go on lines of their own, and what is not text follows the quote.
    private static void AddQuote(IReadOnlyList<TelegramRichBlock> content, TelegramRichText? credit, Context context)
    {
        var rest = new List<TelegramRichBlock>();
        var lines = InlineLines(content, rest);
        if (lines.Count > 0)
        {
            var html = string.Join("<br>", lines.Select(l => l.Html));
            if (lines.Any(l => l.Spoiler))
            {
                context.Blocks.Add("spoiler", new JsonObject { ["text"] = html });
            }
            else
            {
                context.Blocks.Add("quote", new JsonObject { ["text"] = html, ["caption"] = Inline(credit)?.Html ?? string.Empty });
            }
        }

        AddRich(rest, context);
    }

    // A collapsed part opens on a click, as the editor's spoiler: its summary in bold over its text.
    private static void AddDetails(TelegramRichBlock block, Context context)
    {
        var rest = new List<TelegramRichBlock>();
        var lines = InlineLines(block.Blocks, rest);
        if (Inline(block.Text) is { } summary)
        {
            lines.Insert(0, summary with { Html = $"<b>{summary.Html}</b>" });
        }

        if (lines.Count > 0)
        {
            context.Blocks.Add("spoiler", new JsonObject { ["text"] = string.Join("<br>", lines.Select(l => l.Html)) });
        }

        AddRich(rest, context);
    }

    private static void AddList(TelegramRichBlock block, Context context)
    {
        var items = new List<(InlineText Text, int Level)>();
        var rest = new List<TelegramRichBlock>();
        AddItems(block.Items, 0, items, rest);
        if (items.Count > 0)
        {
            if (items.Any(i => i.Text.Spoiler))
            {
                // A hidden part hides the whole list, as it hides a whole paragraph.
                context.Blocks.Add("spoiler", new JsonObject { ["text"] = string.Join("<br>", items.Select(i => i.Text.Html)) });
            }
            else
            {
                var first = block.Items[0];
                var ordered = first.Numbering is not null
                    || (first.Label.TrimStart().Length > 0 && char.IsLetterOrDigit(first.Label.TrimStart()[0]));
                var levels = items.Any(i => i.Level > 0) ? new JsonArray([.. items.Select(i => (JsonNode)i.Level)]) : [];
                context.Blocks.Add("list", new JsonObject
                {
                    ["style"] = ordered ? "ordered" : "unordered",
                    ["items"] = new JsonArray([.. items.Select(i => (JsonNode)i.Text.Html)]),
                    ["levels"] = levels,
                });
            }
        }

        AddRich(rest, context);
    }

    private static void AddItems(
        IReadOnlyList<TelegramRichListItem> source, int level, List<(InlineText Text, int Level)> items, List<TelegramRichBlock> rest)
    {
        foreach (var item in source)
        {
            var lines = InlineLines([.. item.Blocks.Where(b => b.Type != "list")], rest);
            var box = item.Checked switch
            {
                true => "☑ ",
                false => "☐ ",
                null => string.Empty,
            };
            var html = box + string.Join("<br>", lines.Select(l => l.Html));

            // The first item of a list is at its top, whatever Telegram nests.
            var at = items.Count == 0 ? 0 : Math.Min(level, ListMaxLevel);
            items.Add((new InlineText(html, lines.Any(l => l.Spoiler)), at));
            foreach (var nested in item.Blocks.Where(b => b.Type == "list"))
            {
                AddItems(nested.Items, level + 1, items, rest);
            }
        }
    }

    private static void AddCollage(TelegramRichBlock block, Context context)
    {
        var photos = new List<JsonObject>();
        var rest = new List<TelegramRichBlock>();
        foreach (var part in block.Blocks)
        {
            if (part is { Type: "photo", Media: { } media } && Stored(media, context) is { } id
                && media is { Width: > 0, Height: > 0 })
            {
                photos.Add(new JsonObject { ["media"] = id, ["width"] = media.Width, ["height"] = media.Height });
            }
            else
            {
                rest.Add(part);
            }
        }

        var caption = Caption(block, out var captionFits);
        var chunks = photos.Chunk(GalleryMaxItems).ToList();
        for (var i = 0; i < chunks.Count; i++)
        {
            var last = i == chunks.Count - 1;
            var data = chunks[i].Length == 1
                ? chunks[i][0]
                : new JsonObject { ["items"] = new JsonArray([.. chunks[i]]) };
            data["caption"] = last && captionFits ? caption : string.Empty;
            context.Blocks.Add(chunks[i].Length == 1 ? "image" : "gallery", data);
        }

        // A photo that is not shown is named in the note by AddRichFile; the other blocks follow.
        AddRich(rest, context);
        if (chunks.Count == 0 || !captionFits)
        {
            AddCaptionText(block, context.Blocks);
        }
    }

    private static void AddRichFile(TelegramRichBlock block, Context context)
    {
        if (block.Media is not { } media)
        {
            context.Missing.Add(_mediaNames.GetValueOrDefault(block.Type == "voice_note" ? "voice" : block.Type, block.Type));
            AddCaptionText(block, context.Blocks);
            return;
        }

        var name = _mediaNames.GetValueOrDefault(media.Kind, $"файл «{media.Kind}»");
        if (Stored(media, context) is not { } id || (media.Kind == "photo" && media is not { Width: > 0, Height: > 0 }))
        {
            context.Missing.Add(Missing(media, name));
            AddCaptionText(block, context.Blocks);
            return;
        }

        var caption = Caption(block, out var captionFits);
        switch (media.Kind)
        {
            case "photo":
                context.Blocks.Add("image", new JsonObject
                {
                    ["media"] = id,
                    ["width"] = media.Width,
                    ["height"] = media.Height,
                    ["caption"] = captionFits ? caption : string.Empty,
                });
                break;
            case "video" or "animation":
                context.Blocks.Add("video", new JsonObject { ["media"] = id, ["caption"] = captionFits ? caption : string.Empty });
                break;
            case "audio" or "voice":
                context.Blocks.Add("audio", new JsonObject { ["media"] = id, ["caption"] = captionFits ? caption : string.Empty });
                break;
            default:
                context.Blocks.Add("file", new JsonObject
                {
                    ["media"] = id,
                    ["name"] = media.FileName ?? string.Empty,
                    ["size"] = context.Stored[media.FileUniqueId].Size,
                });
                captionFits = false;
                break;
        }

        if (!captionFits)
        {
            AddCaptionText(block, context.Blocks);
        }
    }

    // Rows of the same number of cells: a joined cell is followed by empty ones, a short row is padded.
    private static void AddTable(TelegramRichBlock block, Context context)
    {
        var rows = block.Rows.Select(row => row.SelectMany(cell =>
                new[] { Inline(cell.Text)?.Html ?? string.Empty }.Concat(Enumerable.Repeat(string.Empty, cell.ColumnSpan - 1)))
            .ToList()).Where(r => r.Count > 0).ToList();
        var columns = rows.Count == 0 ? 0 : rows.Max(r => r.Count);
        var textLength = block.Rows.Sum(row => row.Sum(cell => cell.Text.Text.Trim().Length));
        // A table without text shows nothing and is not missed.
        if (columns == 0 || textLength == 0)
        {
            AddRichParagraph(block.Caption, context.Blocks);
            return;
        }

        if (columns > TableMaxColumns || rows.Count > TableMaxRows || textLength > TableMaxTextLength)
        {
            context.Missing.Add(_richNames["table"]);
        }
        else
        {
            var headings = block.Rows[0].Count > 0 && block.Rows[0].All(c => c.Header);
            context.Blocks.Add("table", new JsonObject
            {
                ["withHeadings"] = headings,
                ["content"] = new JsonArray(
                [
                    .. rows.Select(r => (JsonNode)new JsonArray(
                        [.. r.Concat(Enumerable.Repeat(string.Empty, columns - r.Count)).Select(c => (JsonNode)c)])),
                ]),
            });
        }

        AddRichParagraph(block.Caption, context.Blocks);
    }

    // The lines of text a quote, a list item or a collapsed part holds; the other blocks go to rest.
    private static List<InlineText> InlineLines(IEnumerable<TelegramRichBlock> blocks, List<TelegramRichBlock> rest)
    {
        var lines = new List<InlineText>();
        foreach (var block in blocks)
        {
            switch (block.Type)
            {
                case "paragraph" or "footer" or "heading" or "pre" or "pullquote":
                    if (Inline(block.Text) is { } line)
                    {
                        lines.Add(line);
                    }

                    break;
                case "blockquote" or "expandable_blockquote":
                    lines.AddRange(InlineLines(block.Blocks, rest));
                    break;
                case "list":
                    foreach (var item in block.Items)
                    {
                        var inner = InlineLines(item.Blocks, rest);
                        var label = Escape(item.Label.Trim());
                        if (inner.Count > 0)
                        {
                            lines.Add(new InlineText(
                                (label.Length > 0 ? label + " " : string.Empty) + string.Join("<br>", inner.Select(l => l.Html)),
                                inner.Any(l => l.Spoiler)));
                        }
                    }

                    break;
                case "anchor":
                    break;
                default:
                    rest.Add(block);
                    break;
            }
        }

        return lines;
    }

    private static InlineText? Inline(TelegramRichText? rich)
    {
        if (rich is null)
        {
            return null;
        }

        var text = new TelegramText(rich.Text, rich.Entities);
        var (from, to) = text.Trim(0, text.Value.Length);
        return from < to ? new InlineText(text.Html(from, to), text.HasSpoilerIn(from, to)) : null;
    }

    // The caption of a file or a collage with whom it credits, when it fits under the block: shorter than the limit
    // and without a hidden part.
    private static string Caption(TelegramRichBlock block, out bool fits)
    {
        var caption = Inline(block.Caption);
        var credit = Inline(block.Credit);
        var length = (block.Caption?.Text.Trim().Length ?? 0) + (block.Credit?.Text.Trim().Length ?? 0) + 3;
        fits = length <= CaptionMaxLength && caption is not { Spoiler: true } && credit is not { Spoiler: true };
        return (caption, credit) switch
        {
            ({ } c, { } by) => $"{c.Html} — {by.Html}",
            ({ } c, null) => c.Html,
            (null, { } by) => by.Html,
            _ => string.Empty,
        };
    }

    private static void AddCaptionText(TelegramRichBlock block, BlockList blocks)
    {
        AddRichParagraph(block.Caption, blocks);
        AddRichParagraph(block.Credit, blocks);
    }

    private static string? Stored(TelegramMedia media, Context context) =>
        Shown(media) && context.Stored.TryGetValue(media.FileUniqueId, out var copy) ? copy.MediaId.ToString("D") : null;

    private sealed record InlineText(string Html, bool Spoiler);

    private sealed record Context(IReadOnlyDictionary<string, TelegramStoredMedia> Stored, BlockList Blocks, List<string> Missing);
}
