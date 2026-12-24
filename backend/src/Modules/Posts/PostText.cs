using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Platform.Modules.Posts;

/// <summary>
/// The text of a post's blocks without markup (ADR-0094), for the search index: the inline HTML of paragraphs, headers,
/// quotes with their captions, list items, image captions and the text of callouts, warnings and spoilers (ADR-0147),
/// the texts of footnotes (ADR-0152), the cells of tables (ADR-0153) and the names, values and captions of person
/// and number blocks (ADR-0159), a block (a table cell) per line. Delimiters
/// and pictures have no text. A formula in the line (E05-26b, ADR-0151) is its LaTeX source, so the sentence around it
/// stays whole.
/// </summary>
public static partial class PostText
{
    private static readonly string[] _textFields = ["text", "caption"];

    /// <param name="body">The cleaned block document as stored (ADR-0023).</param>
    public static string Of(string body)
    {
        ArgumentNullException.ThrowIfNull(body);
        return Of(JsonNode.Parse(body) as JsonObject);
    }

    /// <summary>
    /// The text of a post without the sources of its formulas (a space in place of each): what the hashtags are read
    /// from, since a <c>#</c> in LaTeX is not a tag.
    /// </summary>
    public static string WithoutFormulas(string body)
    {
        ArgumentNullException.ThrowIfNull(body);
        return Of(BlocksOf(JsonNode.Parse(body) as JsonObject), html => Plain(Formulas().Replace(html, " ")));
    }

    /// <param name="body">The parsed block document; <c>null</c> has no text.</param>
    public static string Of(JsonObject? body) => Of(BlocksOf(body), Plain);

    private static string Of(IEnumerable<JsonObject> blocks, Func<string, string> plainOf)
    {
        var text = new StringBuilder();
        foreach (var plain in blocks.SelectMany(block => TextOf(block, plainOf)))
        {
            text.Append(plain).Append('\n');
        }

        return text.ToString().TrimEnd('\n');
    }

    /// <summary>The inline HTML of the text fields of a block document, in reading order (mentions read them, ADR-0148).</summary>
    public static IEnumerable<string> InlineFields(JsonObject? body) => BlocksOf(body).SelectMany(InlineFieldsOf);

    /// <summary>
    /// The plain text of each block of a document, in order (E07-09, ADR-0156): what the history of versions compares.
    /// A block without text (a picture, a delimiter) has an empty one; the fields of a block go one per line.
    /// </summary>
    public static IReadOnlyList<BlockText> Blocks(JsonObject? body) =>
    [
        .. BlocksOf(body).Select(block => new BlockText(
            block["id"] is JsonValue id && id.TryGetValue<string>(out var key) ? key : string.Empty,
            block["type"] is JsonValue type && type.TryGetValue<string>(out var name) ? name : string.Empty,
            string.Join('\n', TextOf(block, Plain).Concat(PollTextOf(block).Where(text => text.Length > 0))))),
    ];

    // The plain fields of a block first (the name of a person, the value of a number, ADR-0159), then its inline HTML
    // without markup; an empty field gives no line.
    private static IEnumerable<string> TextOf(JsonObject block, Func<string, string> plainOf) =>
        PlainFieldsOf(block).Concat(InlineFieldsOf(block).Select(plainOf)).Where(text => text.Length > 0);

    // The name of a person's card and the value of a number block (E05-19, ADR-0159): plain text already, never HTML.
    private static IEnumerable<string> PlainFieldsOf(JsonObject block)
    {
        var field = block["type"] is JsonValue type && type.TryGetValue<string>(out var name)
            ? name switch { "person" => "name", "number" => "value", _ => null }
            : null;
        if (field is not null && block["data"]?[field] is JsonValue value && value.TryGetValue<string>(out var text))
        {
            yield return text.Trim();
        }
    }

    // The question and the options of a poll block (ADR-0146): plain text already, not inline HTML.
    private static IEnumerable<string> PollTextOf(JsonObject block)
    {
        if (block["type"] is not JsonValue type || !type.TryGetValue<string>(out var name) || name != "poll"
            || block["data"] is not JsonObject data)
        {
            return [];
        }

        var options = data["options"] is JsonArray all ? all.Select(option => option?["text"]) : [];
        return new[] { data["question"] }.Concat(options)
            .Select(field => field is JsonValue value && value.TryGetValue<string>(out var text) ? text.Trim() : string.Empty);
    }

    private static IEnumerable<JsonObject> BlocksOf(JsonObject? body) =>
        body?["blocks"] is JsonArray blocks ? blocks.OfType<JsonObject>() : [];

    private static IEnumerable<string> InlineFieldsOf(JsonObject block)
    {
        if (block["data"] is not JsonObject data)
        {
            yield break;
        }

        // A list's items are strings; an entry of the footnotes block is an object with its text (ADR-0152).
        var footnotes = block["type"] is JsonValue type && type.TryGetValue<string>(out var name) && name == "footnotes";
        var fields = _textFields.Select(f => data[f])
            .Concat(data["items"] is JsonArray items
                ? footnotes ? items.Select(item => item?["text"]) : items
                : [])
            .Concat(data["content"] is JsonArray rows
                ? rows.OfType<JsonArray>().SelectMany(row => row) // The cells of a table, row by row (ADR-0153).
                : []);
        foreach (var field in fields)
        {
            if (field is JsonValue value && value.TryGetValue<string>(out var inline))
            {
                yield return inline;
            }
        }
    }

    // The inline HTML is already cleaned by the allow list (ADR-0023): a line break becomes a space, other tags go
    // without one, so a word half in bold stays one word.
    private static string Plain(string html) =>
        Spaces().Replace(WebUtility.HtmlDecode(Tags().Replace(LineBreaks().Replace(html, " "), string.Empty)), " ").Trim();

    [GeneratedRegex(@"<br\s*/?>", RegexOptions.IgnoreCase)]
    private static partial Regex LineBreaks();

    // A formula exactly as the cleaning writes it (InlineHtml, ADR-0151): its source is escaped text.
    [GeneratedRegex("<span data-formula=\"\">[^<]*</span>")]
    private static partial Regex Formulas();

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex Tags();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}

/// <summary>The plain text of one block of a post (E07-09, ADR-0156).</summary>
/// <param name="Id">The block's id in the document.</param>
/// <param name="Type">The block's type, for example <c>paragraph</c> or <c>image</c>.</param>
/// <param name="Text">Its text without markup, a field per line; empty for a block without text.</param>
public sealed record BlockText(string Id, string Type, string Text);
