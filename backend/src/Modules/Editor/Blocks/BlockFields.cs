using System.Text.Json;
using System.Text.Json.Nodes;
using Platform.Modules.Editor.Contracts;

namespace Platform.Modules.Editor.Blocks;

/// <summary>One field of a block's <c>data</c>: its name, whether it must be present, and how its value is read.</summary>
public abstract class BlockField
{
    protected BlockField(string name, JsonNode? defaultValue)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
        DefaultValue = defaultValue;
    }

    public string Name { get; }

    /// <summary>The value written when the field is absent; a field without one is required.</summary>
    public JsonNode? DefaultValue { get; }

    public bool IsRequired => DefaultValue is null;

    /// <summary>The value in canonical form, or <c>null</c> after adding an error at <paramref name="path"/>.</summary>
    public abstract JsonNode? Read(JsonElement value, string path, ICollection<BlockDocumentError> errors);

    /// <summary>
    /// Whether the canonical <paramref name="value"/> is something a reader sees: text for a text field; never for a
    /// setting such as a level or a style (ADR-0046).
    /// </summary>
    public virtual bool HasContent(JsonNode? value) => false;

    /// <summary>
    /// The cleaned inline HTML the canonical <paramref name="value"/> holds, each text with the end of its path
    /// (empty for the field itself); none for a field that is not inline HTML (<see cref="InlineFormulas"/>).
    /// </summary>
    public virtual IEnumerable<(string Path, string Html)> InlineTexts(JsonNode? value) => [];
}

/// <summary>
/// A string of inline HTML, cleaned by <see cref="InlineHtml"/>; with <paramref name="maxTextLength"/>, the text a
/// reader sees (<see cref="InlineHtml.TextLength"/>) is at most that long.
/// </summary>
public sealed class InlineHtmlField(string name, InlineHtml html, string? defaultValue = null, int? maxTextLength = null)
    : BlockField(name, defaultValue is null ? null : JsonValue.Create(defaultValue))
{
    public int? MaxTextLength { get; } = maxTextLength;

    public override JsonNode? Read(JsonElement value, string path, ICollection<BlockDocumentError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (value.ValueKind != JsonValueKind.String)
        {
            errors.Add(new(path, "Must be a string."));
            return null;
        }

        var cleaned = html.Clean(value.GetString()!);
        if (MaxTextLength is { } max && InlineHtml.TextLength(cleaned) > max)
        {
            errors.Add(new(path, $"Must be at most {max} characters long."));
            return null;
        }

        return JsonValue.Create(cleaned);
    }

    public override bool HasContent(JsonNode? value) =>
        value is JsonValue text && text.TryGetValue<string>(out var html) && InlineHtml.HasText(html);

    public override IEnumerable<(string Path, string Html)> InlineTexts(JsonNode? value) =>
        [(string.Empty, value!.GetValue<string>())];
}

/// <summary>A string from a fixed set.</summary>
public sealed class ChoiceField(string name, IReadOnlyList<string> choices, string? defaultValue = null)
    : BlockField(name, defaultValue is null ? null : JsonValue.Create(defaultValue))
{
    public IReadOnlyList<string> Choices { get; } = choices;

    public override JsonNode? Read(JsonElement value, string path, ICollection<BlockDocumentError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (value.ValueKind == JsonValueKind.String && Choices.Contains(value.GetString(), StringComparer.Ordinal))
        {
            return JsonValue.Create(value.GetString());
        }

        errors.Add(new(path, $"Must be one of: {string.Join(", ", Choices)}."));
        return null;
    }
}

/// <summary>An integer from a fixed set.</summary>
public sealed class IntegerChoiceField(string name, IReadOnlyList<int> choices)
    : BlockField(name, null)
{
    public IReadOnlyList<int> Choices { get; } = choices;

    public override JsonNode? Read(JsonElement value, string path, ICollection<BlockDocumentError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) && Choices.Contains(number))
        {
            return JsonValue.Create(number);
        }

        errors.Add(new(path, $"Must be one of: {string.Join(", ", Choices)}."));
        return null;
    }
}

/// <summary>A non-empty array of inline HTML strings, each cleaned by <see cref="InlineHtml"/>.</summary>
public sealed class InlineHtmlListField(string name, InlineHtml html) : BlockField(name, null)
{
    public override JsonNode? Read(JsonElement value, string path, ICollection<BlockDocumentError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() == 0)
        {
            errors.Add(new(path, "Must be a non-empty array of strings."));
            return null;
        }

        var items = new JsonArray();
        var index = 0;
        var valid = true;
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                items.Add(JsonValue.Create(html.Clean(item.GetString()!)));
            }
            else
            {
                errors.Add(new($"{path}[{index}]", "Must be a string."));
                valid = false;
            }

            index++;
        }

        return valid ? items : null;
    }

    public override bool HasContent(JsonNode? value) =>
        value is JsonArray items
        && items.Any(item => item is JsonValue text && text.TryGetValue<string>(out var html) && InlineHtml.HasText(html));

    public override IEnumerable<(string Path, string Html)> InlineTexts(JsonNode? value) =>
        value!.AsArray().Select((item, index) => ($"[{index}]", item!.GetValue<string>()));
}

/// <summary>An array of integers from 0 to a maximum, empty when absent: the nesting levels of list items.</summary>
public sealed class LevelListField(string name, int maxLevel) : BlockField(name, new JsonArray())
{
    public int MaxLevel { get; } = maxLevel;

    public override JsonNode? Read(JsonElement value, string path, ICollection<BlockDocumentError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (value.ValueKind != JsonValueKind.Array)
        {
            errors.Add(new(path, "Must be an array of levels."));
            return null;
        }

        var levels = new JsonArray();
        var index = 0;
        var valid = true;
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out var level) && level >= 0 && level <= MaxLevel)
            {
                levels.Add(JsonValue.Create(level));
            }
            else
            {
                errors.Add(new($"{path}[{index}]", $"Must be an integer from 0 to {MaxLevel}."));
                valid = false;
            }

            index++;
        }

        return valid ? levels : null;
    }
}

/// <summary>
/// The identifier of an uploaded file (ADR-0030), a UUID written in canonical lowercase form. Whether the file exists
/// and whose it is, the module that stores the document checks (ADR-0049): the Editor module has no data of its own.
/// A file is something a reader sees, so it is content (ADR-0046).
/// </summary>
public sealed class MediaIdField(string name) : BlockField(name, null)
{
    public override JsonNode? Read(JsonElement value, string path, ICollection<BlockDocumentError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (value.ValueKind == JsonValueKind.String && Guid.TryParseExact(value.GetString(), "D", out var id)
            && id != Guid.Empty)
        {
            return JsonValue.Create(id.ToString("D"));
        }

        errors.Add(new(path, "Must be the identifier of an uploaded file."));
        return null;
    }

    public override bool HasContent(JsonNode? value) => value is JsonValue;
}

/// <summary>
/// The identifier of an uploaded file, or an empty string for none (the picture of a link card, E05-13, ADR-0144).
/// </summary>
public sealed class OptionalMediaIdField(string name) : BlockField(name, JsonValue.Create(string.Empty))
{
    public override JsonNode? Read(JsonElement value, string path, ICollection<BlockDocumentError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (value.ValueKind == JsonValueKind.String && value.GetString() is { Length: 0 })
        {
            return JsonValue.Create(string.Empty);
        }

        if (value.ValueKind == JsonValueKind.String && Guid.TryParseExact(value.GetString(), "D", out var id)
            && id != Guid.Empty)
        {
            return JsonValue.Create(id.ToString("D"));
        }

        errors.Add(new(path, "Must be empty or the identifier of an uploaded file."));
        return null;
    }
}

/// <summary>An integer from 1 to a maximum: a side of a picture in pixels.</summary>
public sealed class PixelSizeField(string name, int max) : BlockField(name, null)
{
    public int Max { get; } = max;

    public override JsonNode? Read(JsonElement value, string path, ICollection<BlockDocumentError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var size) && size >= 1 && size <= Max)
        {
            return JsonValue.Create(size);
        }

        errors.Add(new(path, $"Must be an integer from 1 to {Max}."));
        return null;
    }
}

/// <summary>The size of an uploaded file in bytes (E05-18, ADR-0158): a whole number from 1.</summary>
public sealed class FileSizeField(string name) : BlockField(name, null)
{
    public override JsonNode? Read(JsonElement value, string path, ICollection<BlockDocumentError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var size) && size >= 1)
        {
            return JsonValue.Create(size);
        }

        errors.Add(new(path, "Must be a whole number of bytes from 1."));
        return null;
    }
}

/// <summary>
/// The pictures of a gallery (E05-12, ADR-0133): an array of 1 to <paramref name="maxItems"/> objects
/// <c>{"media", "width", "height"}</c>, each read as the same fields of an image block, in the order the reader sees.
/// The limit is the server's: a client that sends more is refused, whatever its own editor allows.
/// </summary>
public sealed class GalleryItemsField(string name, int maxItems, int maxSide) : BlockField(name, null)
{
    private readonly BlockField[] _itemFields =
        [new MediaIdField("media"), new PixelSizeField("width", maxSide), new PixelSizeField("height", maxSide)];

    public int MaxItems { get; } = maxItems;

    public override JsonNode? Read(JsonElement value, string path, ICollection<BlockDocumentError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() == 0 || value.GetArrayLength() > MaxItems)
        {
            errors.Add(new(path, $"Must be an array of 1 to {MaxItems} pictures."));
            return null;
        }

        var before = errors.Count;
        var items = new JsonArray();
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
            foreach (var unknown in given.Keys.Where(key => !_itemFields.Any(f => f.Name == key)))
            {
                errors.Add(new(JsonObjects.Child(itemPath, unknown), "Unknown field of a gallery picture."));
            }

            var picture = new JsonObject();
            foreach (var field in _itemFields)
            {
                if (given.TryGetValue(field.Name, out var fieldValue))
                {
                    picture[field.Name] = field.Read(fieldValue, JsonObjects.Child(itemPath, field.Name), errors);
                }
                else
                {
                    errors.Add(new(JsonObjects.Child(itemPath, field.Name), "Required."));
                }
            }

            items.Add(picture);
        }

        return errors.Count == before ? items : null;
    }

    public override bool HasContent(JsonNode? value) => value is JsonArray { Count: > 0 };
}

/// <summary>
/// A line of plain text, such as the title of an embed (E05-14, ADR-0140): kept as text, never as markup; runs of white
/// space, line breaks and control characters become single spaces, and the result is at most
/// <paramref name="maxLength"/> characters long.
/// </summary>
public sealed class PlainTextField(string name, int maxLength, string? defaultValue = null)
    : BlockField(name, defaultValue is null ? null : JsonValue.Create(defaultValue))
{
    public override JsonNode? Read(JsonElement value, string path, ICollection<BlockDocumentError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (value.ValueKind != JsonValueKind.String)
        {
            errors.Add(new(path, "Must be a string."));
            return null;
        }

        var text = new System.Text.StringBuilder();
        var space = false;
        foreach (var c in value.GetString()!)
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c))
            {
                space = text.Length > 0;
                continue;
            }

            if (space)
            {
                text.Append(' ');
                space = false;
            }

            text.Append(c);
        }

        if (text.Length > maxLength)
        {
            errors.Add(new(path, $"Must be at most {maxLength} characters long."));
            return null;
        }

        return JsonValue.Create(text.ToString());
    }
}

/// <summary>
/// An absolute http(s) link of at most <see cref="EmbedLinks.MaxUrlLength"/> characters without a user name (E05-14,
/// ADR-0140), kept in its canonical form and without its fragment.
/// </summary>
public sealed class LinkField(string name) : BlockField(name, null)
{
    public override JsonNode? Read(JsonElement value, string path, ICollection<BlockDocumentError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (value.ValueKind == JsonValueKind.String && EmbedLinks.ParseLink(value.GetString()) is { } link)
        {
            return JsonValue.Create(link.AbsoluteUri);
        }

        errors.Add(new(path, "Must be an absolute http(s) link without a user name."));
        return null;
    }

    public override bool HasContent(JsonNode? value) => value is JsonValue;
}

/// <summary>
/// The text of a code block (E05-15, ADR-0145): kept as plain text exactly as typed, never as markup, so indentation,
/// runs of spaces, tabs and blank lines stay. Line ends become <c>\n</c>; control characters other than the tab and the
/// line end are dropped. The result is at most <paramref name="maxLength"/> characters long.
/// </summary>
public sealed class CodeTextField(string name, int maxLength) : BlockField(name, null)
{
    public override JsonNode? Read(JsonElement value, string path, ICollection<BlockDocumentError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (value.ValueKind != JsonValueKind.String)
        {
            errors.Add(new(path, "Must be a string."));
            return null;
        }

        var source = value.GetString()!.Replace("\r\n", "\n", StringComparison.Ordinal);
        var text = new System.Text.StringBuilder(source.Length);
        foreach (var c in source)
        {
            if (c == '\r')
            {
                text.Append('\n');
            }
            else if (c is '\t' or '\n' || !char.IsControl(c))
            {
                text.Append(c);
            }
        }

        if (text.Length > maxLength)
        {
            errors.Add(new(path, $"Must be at most {maxLength} characters long."));
            return null;
        }

        return JsonValue.Create(text.ToString());
    }

    public override bool HasContent(JsonNode? value) =>
        value is JsonValue text && text.TryGetValue<string>(out var code) && !string.IsNullOrWhiteSpace(code);
}

/// <summary>A yes or no setting of a block, such as the anonymous mode of a poll (E05-16, ADR-0146).</summary>
public sealed class BooleanField(string name, bool defaultValue) : BlockField(name, JsonValue.Create(defaultValue))
{
    public override JsonNode? Read(JsonElement value, string path, ICollection<BlockDocumentError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (value.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            return JsonValue.Create(value.GetBoolean());
        }

        errors.Add(new(path, "Must be true or false."));
        return null;
    }
}

/// <summary>
/// An identifier the server gave, or an empty string for none yet (a poll and its options, E05-16, ADR-0146). The
/// schema only checks its form: what it names is decided by the module that gave it, never by the client.
/// </summary>
public sealed class OptionalIdField(string name) : BlockField(name, JsonValue.Create(string.Empty))
{
    public override JsonNode? Read(JsonElement value, string path, ICollection<BlockDocumentError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (value.ValueKind == JsonValueKind.String && value.GetString() is { Length: 0 })
        {
            return JsonValue.Create(string.Empty);
        }

        if (value.ValueKind == JsonValueKind.String && Guid.TryParseExact(value.GetString(), "D", out var id)
            && id != Guid.Empty)
        {
            return JsonValue.Create(id.ToString("D"));
        }

        errors.Add(new(path, "Must be empty or an identifier."));
        return null;
    }
}

/// <summary>
/// The identifier of a thing of another module (the post an embedded post names, E05-20, ADR-0160). The schema only
/// checks its form: what it names is decided by the module that stores the document.
/// </summary>
public sealed class IdField(string name) : BlockField(name, null)
{
    public override JsonNode? Read(JsonElement value, string path, ICollection<BlockDocumentError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (value.ValueKind == JsonValueKind.String && Guid.TryParseExact(value.GetString(), "D", out var id)
            && id != Guid.Empty)
        {
            return JsonValue.Create(id.ToString("D"));
        }

        errors.Add(new(path, "Must be an identifier."));
        return null;
    }

    public override bool HasContent(JsonNode? value) => value is JsonValue;
}

/// <summary>
/// The options of a poll (E05-16, ADR-0146): an array of <paramref name="minItems"/> to <paramref name="maxItems"/>
/// objects <c>{"id", "text"}</c> in the order the reader sees. The id is the server's (empty for a new option); the
/// text is a line of plain text of 1 to <paramref name="maxTextLength"/> characters, and no two options read the same.
/// </summary>
public sealed class PollOptionsField(string name, int minItems, int maxItems, int maxTextLength) : BlockField(name, null)
{
    private readonly BlockField[] _itemFields = [new OptionalIdField("id"), new PlainTextField("text", maxTextLength)];

    public override JsonNode? Read(JsonElement value, string path, ICollection<BlockDocumentError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() < minItems
            || value.GetArrayLength() > maxItems)
        {
            errors.Add(new(path, $"Must be an array of {minItems} to {maxItems} options."));
            return null;
        }

        var before = errors.Count;
        var items = new JsonArray();
        var texts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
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
            foreach (var unknown in given.Keys.Where(key => !_itemFields.Any(f => f.Name == key)))
            {
                errors.Add(new(JsonObjects.Child(itemPath, unknown), "Unknown field of a poll option."));
            }

            var option = new JsonObject();
            foreach (var field in _itemFields)
            {
                if (given.TryGetValue(field.Name, out var fieldValue))
                {
                    option[field.Name] = field.Read(fieldValue, JsonObjects.Child(itemPath, field.Name), errors);
                }
                else if (field.IsRequired)
                {
                    errors.Add(new(JsonObjects.Child(itemPath, field.Name), "Required."));
                }
                else
                {
                    option[field.Name] = field.DefaultValue!.DeepClone();
                }
            }

            if (option["text"]?.GetValue<string>() is { } text)
            {
                if (text.Length == 0)
                {
                    errors.Add(new(JsonObjects.Child(itemPath, "text"), "An option needs its text."));
                }
                else if (!texts.Add(text))
                {
                    errors.Add(new(JsonObjects.Child(itemPath, "text"), "Two options cannot read the same."));
                }
            }

            if (option["id"]?.GetValue<string>() is { Length: > 0 } id && !ids.Add(id))
            {
                errors.Add(new(JsonObjects.Child(itemPath, "id"), "Two options cannot have the same id."));
            }

            items.Add(option);
        }

        return errors.Count == before ? items : null;
    }

    public override bool HasContent(JsonNode? value) => value is JsonArray { Count: > 0 };
}

/// <summary>
/// The cells of a table (E05-28, ADR-0153): rows of inline HTML strings, each cleaned by <see cref="InlineHtml"/> as a
/// paragraph's text and without footnote markers (a table holds no footnotes). Every row has the same number of cells,
/// from one to <c>maxColumns</c>, and there are one to <c>maxRows</c> rows; the text a reader sees in all the cells
/// together is at most <c>maxTextLength</c> characters long.
/// </summary>
public sealed class TableCellsField(string name, InlineHtml html, int maxColumns, int maxRows, int maxTextLength)
    : BlockField(name, null)
{
    public override JsonNode? Read(JsonElement value, string path, ICollection<BlockDocumentError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() == 0 || value.GetArrayLength() > maxRows)
        {
            errors.Add(new(path, $"Must be an array of 1 to {maxRows} rows."));
            return null;
        }

        var before = errors.Count;
        var rows = new JsonArray();
        var columns = -1;
        var textLength = 0;
        var index = 0;
        foreach (var row in value.EnumerateArray())
        {
            var rowPath = $"{path}[{index++}]";
            if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() == 0 || row.GetArrayLength() > maxColumns)
            {
                errors.Add(new(rowPath, $"Must be an array of 1 to {maxColumns} cells."));
                continue;
            }

            if (columns < 0)
            {
                columns = row.GetArrayLength();
            }
            else if (row.GetArrayLength() != columns)
            {
                errors.Add(new(rowPath, "Every row must have the same number of cells."));
                continue;
            }

            var cells = new JsonArray();
            var cell = 0;
            foreach (var item in row.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String)
                {
                    errors.Add(new($"{rowPath}[{cell}]", "Must be a string."));
                }
                else
                {
                    var cleaned = Footnotes.WithoutMarkers(html.Clean(item.GetString()!));
                    textLength += InlineHtml.TextLength(cleaned);
                    cells.Add(JsonValue.Create(cleaned));
                }

                cell++;
            }

            rows.Add(cells);
        }

        if (errors.Count == before && textLength > maxTextLength)
        {
            errors.Add(new(path, $"The text of all cells must be at most {maxTextLength} characters long."));
        }

        return errors.Count == before ? rows : null;
    }

    public override bool HasContent(JsonNode? value) =>
        value is JsonArray rows
        && rows.OfType<JsonArray>().Any(row => row.Any(cell =>
            cell is JsonValue text && text.TryGetValue<string>(out var html) && InlineHtml.HasText(html)));

    public override IEnumerable<(string Path, string Html)> InlineTexts(JsonNode? value) =>
        value!.AsArray().SelectMany((row, r) => row!.AsArray().Select((cell, c) => ($"[{r}][{c}]", cell!.GetValue<string>())));
}
