using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Platform.Modules.Posts;

/// <summary>
/// The text of a post's blocks without markup (ADR-0094), for the search index: the inline HTML of paragraphs, headers,
/// quotes with their captions, list items, image captions and the text of callouts, warnings and spoilers (ADR-0147),
/// the texts of footnotes (ADR-0152) and the cells of tables (ADR-0153), a block (a table cell) per line. Delimiters
/// and pictures have no text.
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

    /// <param name="body">The parsed block document; <c>null</c> has no text.</param>
    public static string Of(JsonObject? body)
    {
        var text = new StringBuilder();
        foreach (var inline in InlineFields(body))
        {
            if (Plain(inline) is { Length: > 0 } plain)
            {
                text.Append(plain).Append('\n');
            }
        }

        return text.ToString().TrimEnd('\n');
    }

    /// <summary>The inline HTML of the text fields of a block document, in reading order (mentions read them, ADR-0148).</summary>
    public static IEnumerable<string> InlineFields(JsonObject? body)
    {
        if (body?["blocks"] is not JsonArray blocks)
        {
            yield break;
        }

        foreach (var block in blocks.OfType<JsonObject>())
        {
            if (block["data"] is not JsonObject data)
            {
                continue;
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
    }

    // The inline HTML is already cleaned by the allow list (ADR-0023): a line break becomes a space, other tags go
    // without one, so a word half in bold stays one word.
    private static string Plain(string html) =>
        Spaces().Replace(WebUtility.HtmlDecode(Tags().Replace(LineBreaks().Replace(html, " "), string.Empty)), " ").Trim();

    [GeneratedRegex(@"<br\s*/?>", RegexOptions.IgnoreCase)]
    private static partial Regex LineBreaks();

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex Tags();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
