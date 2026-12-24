using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Platform.Modules.Editor.Contracts;

namespace Platform.Modules.Editor.Blocks;

/// <summary>
/// Footnotes and the list of sources (E05-27, ADR-0152). A marker in the text is
/// <c>&lt;sup data-footnote="&lt;id&gt;"&gt;&lt;/sup&gt;</c> (<see cref="InlineHtml"/>); its entry — the text of the
/// footnote and the address of its source, if any — is in the one <c>footnotes</c> block of the document, which is
/// always the last. Numbers are never stored: the reader's page counts the markers in reading order. On every save the
/// document is put right: a marker without an entry goes, an entry no marker points to goes, the entries are put in the
/// order of their first markers, and a footnotes block left without entries goes.
/// </summary>
public static partial class Footnotes
{
    /// <summary>The most footnotes one post holds: a long article with sources, while a post stays a text.</summary>
    public const int MaxItems = 200;

    /// <summary>The longest text of a footnote, in characters a reader sees: a paragraph, not a chapter.</summary>
    public const int TextMaxLength = 1000;

    /// <summary>The ids of the markers in cleaned inline HTML, in reading order.</summary>
    public static IEnumerable<string> MarkerIds(string cleanedHtml)
    {
        ArgumentNullException.ThrowIfNull(cleanedHtml);
        return Marker().Matches(cleanedHtml).Select(m => m.Groups[1].Value);
    }

    /// <summary>Cleaned inline HTML without its footnote markers (the text of a footnote holds none).</summary>
    public static string WithoutMarkers(string cleanedHtml)
    {
        ArgumentNullException.ThrowIfNull(cleanedHtml);
        return Marker().Replace(cleanedHtml, string.Empty);
    }

    /// <summary>
    /// Puts the footnotes of a read document right (the summary above); a second footnotes block is an error. Runs once
    /// every block has been read without errors, on the canonical blocks.
    /// </summary>
    public static void Reconcile(BlockSchemaSet schemas, JsonArray blocks, ICollection<BlockDocumentError> errors)
    {
        ArgumentNullException.ThrowIfNull(schemas);
        ArgumentNullException.ThrowIfNull(blocks);
        ArgumentNullException.ThrowIfNull(errors);
        JsonObject? notes = null;
        for (var index = 0; index < blocks.Count; index++)
        {
            if (blocks[index]!["type"]!.GetValue<string>() != BlockSchemas.Footnotes)
            {
                continue;
            }

            if (notes is not null)
            {
                errors.Add(new($"blocks[{index}].type", "A document has at most one footnotes block."));
                return;
            }

            notes = blocks[index]!.AsObject();
        }

        var entries = new Dictionary<string, JsonNode>(StringComparer.Ordinal);
        if (notes?["data"]?["items"] is JsonArray items)
        {
            foreach (var item in items)
            {
                entries[item!["id"]!.GetValue<string>()] = item;
            }
        }

        var order = new List<string>();
        foreach (var block in blocks.OfType<JsonObject>().Where(b => !ReferenceEquals(b, notes)))
        {
            if (!schemas.Blocks.TryGetValue(block["type"]!.GetValue<string>(), out var schema)
                || block["data"] is not JsonObject data)
            {
                continue;
            }

            foreach (var field in schema.Fields)
            {
                if (field is InlineHtmlField && data[field.Name] is JsonValue text)
                {
                    data[field.Name] = Keep(text.GetValue<string>(), entries, order);
                }
                else if (field is InlineHtmlListField && data[field.Name] is JsonArray list)
                {
                    for (var i = 0; i < list.Count; i++)
                    {
                        list[i] = Keep(list[i]!.GetValue<string>(), entries, order);
                    }
                }
            }
        }

        if (notes is null)
        {
            return;
        }

        blocks.Remove(notes);
        if (order.Count == 0)
        {
            return;
        }

        notes["data"]!["items"] = new JsonArray([.. order.Select(id => entries[id].DeepClone())]);
        blocks.Add(notes);
    }

    // The markers whose entries exist stay, and the first of each id takes its place in the order; the rest go.
    private static string Keep(string html, Dictionary<string, JsonNode> entries, List<string> order) =>
        Marker().Replace(html, match =>
        {
            var id = match.Groups[1].Value;
            if (!entries.ContainsKey(id))
            {
                return string.Empty;
            }

            if (!order.Contains(id, StringComparer.Ordinal))
            {
                order.Add(id);
            }

            return match.Value;
        });

    // The marker exactly as InlineHtml writes it: the id in its "D" form and nothing inside.
    [GeneratedRegex("<sup data-footnote=\"([0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})\"></sup>", RegexOptions.CultureInvariant)]
    private static partial Regex Marker();
}

/// <summary>
/// The entries of the footnotes block (E05-27, ADR-0152): up to <paramref name="maxItems"/> objects
/// <c>{"id", "text", "url"}</c>. The id is an identifier the editor gave, one per entry; the text is inline HTML cleaned
/// as a paragraph's, without footnote markers, at most <paramref name="maxTextLength"/> characters; the url is empty or
/// the absolute http(s) address of the source.
/// </summary>
public sealed class FootnoteItemsField(string name, InlineHtml html, int maxItems, int maxTextLength) : BlockField(name, null)
{
    private static readonly string[] _itemFields = ["id", "text", "url"];

    private readonly InlineHtmlField _text = new("text", html, defaultValue: string.Empty, maxTextLength: maxTextLength);

    public override JsonNode? Read(JsonElement value, string path, ICollection<BlockDocumentError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() > maxItems)
        {
            errors.Add(new(path, $"Must be an array of at most {maxItems} footnotes."));
            return null;
        }

        var before = errors.Count;
        var items = new JsonArray();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var index = 0;
        foreach (var item in value.EnumerateArray())
        {
            var itemPath = $"{path}[{index++}]";
            if (item.ValueKind != JsonValueKind.Object)
            {
                errors.Add(new(itemPath, "Must be an object."));
                continue;
            }

            var given = JsonObjects.Properties(item, itemPath, errors);
            foreach (var unknown in given.Keys.Where(key => !_itemFields.Contains(key, StringComparer.Ordinal)))
            {
                errors.Add(new(JsonObjects.Child(itemPath, unknown), "Unknown field of a footnote."));
            }

            string? id = null;
            if (!given.TryGetValue("id", out var idValue) || idValue.ValueKind != JsonValueKind.String
                || !Guid.TryParse(idValue.GetString(), out var guid) || guid == Guid.Empty)
            {
                errors.Add(new(JsonObjects.Child(itemPath, "id"), "Must be an identifier."));
            }
            else if (!ids.Add(id = guid.ToString("D")))
            {
                errors.Add(new(JsonObjects.Child(itemPath, "id"), "Two footnotes cannot have the same id."));
            }

            var text = given.TryGetValue("text", out var textValue)
                ? _text.Read(textValue, JsonObjects.Child(itemPath, "text"), errors)
                : JsonValue.Create(string.Empty);

            var url = string.Empty;
            if (given.TryGetValue("url", out var urlValue))
            {
                if (urlValue.ValueKind == JsonValueKind.String && urlValue.GetString() is { Length: 0 })
                {
                    url = string.Empty;
                }
                else if (urlValue.ValueKind == JsonValueKind.String && EmbedLinks.ParseLink(urlValue.GetString()) is { } link)
                {
                    url = link.AbsoluteUri;
                }
                else
                {
                    errors.Add(new(JsonObjects.Child(itemPath, "url"), "Must be empty or an absolute http(s) link without a user name."));
                }
            }

            if (id is not null && text is not null)
            {
                items.Add(new JsonObject
                {
                    ["id"] = id,
                    ["text"] = Footnotes.WithoutMarkers(text.GetValue<string>()),
                    ["url"] = url,
                });
            }
        }

        return errors.Count == before ? items : null;
    }

    public override IEnumerable<(string Path, string Html)> InlineTexts(JsonNode? value) =>
        value!.AsArray().Select((item, index) => ($"[{index}].text", item!["text"]!.GetValue<string>()));
}
