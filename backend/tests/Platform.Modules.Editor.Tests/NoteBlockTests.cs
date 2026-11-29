using System.Text.Json;
using Platform.Modules.Editor.Blocks;
using Platform.Modules.Editor.Contracts;

namespace Platform.Modules.Editor.Tests;

/// <summary>
/// The schemas of the «Врезка», «Предупреждение» and «Спойлер» blocks (E05-17, ADR-0147): one text in inline HTML,
/// cleaned by the same allow list as a paragraph's.
/// </summary>
public sealed class NoteBlockTests
{
    private readonly BlockDocumentValidator _validator = new(BlockSchemas.All(new InlineHtml()));

    [Theory]
    [InlineData("callout")]
    [InlineData("warning")]
    [InlineData("spoiler")]
    public void InlineMarkupOfTheTextIsKept(string type)
    {
        const string text = """<b>Жирный</b>, <i>курсив</i>, <mark>маркер</mark> и <a href="https://example.com/">ссылка</a><br>вторая строка""";

        var result = Validate(type, new { text });

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        var data = result.Document!["blocks"]![0]!["data"]!;
        var kept = data["text"]!.GetValue<string>();
        Assert.StartsWith("<b>Жирный</b>, <i>курсив</i>, <mark>маркер</mark> и <a href=\"https://example.com/\"", kept, StringComparison.Ordinal);
        Assert.EndsWith(">ссылка</a><br>вторая строка", kept, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("callout")]
    [InlineData("warning")]
    [InlineData("spoiler")]
    public void RawHtmlIsCleanedAsInAParagraph(string type)
    {
        const string text = """<script>alert(1)</script><img src=x onerror=alert(1)><b onclick="x()">да</b><div>блок</div>""";
        var paragraph = Validate("paragraph", new { text });

        var result = Validate(type, new { text });

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        var cleaned = result.Document!["blocks"]![0]!["data"]!["text"]!.GetValue<string>();
        Assert.Equal(paragraph.Document!["blocks"]![0]!["data"]!["text"]!.GetValue<string>(), cleaned);
        Assert.DoesNotContain("<script", cleaned, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onerror", cleaned, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onclick", cleaned, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<b>да</b>", cleaned, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("spoiler", """{}""", "blocks[0].data.text")]
    [InlineData("callout", """{"text": 1}""", "blocks[0].data.text")]
    [InlineData("warning", """{"text": "x", "title": "y"}""", "blocks[0].data.title")]
    public void ABlockOutsideTheSchemaIsRefused(string type, string data, string path)
    {
        var result = Validate(type, data);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Path == path);
    }

    private BlockDocumentResult Validate(string type, object data) => Validate(type, JsonSerializer.Serialize(data));

    private BlockDocumentResult Validate(string type, string data) =>
        _validator.Validate(JsonDocument.Parse($$"""{"version": 1, "blocks": [{"id": "n1", "type": "{{type}}", "data": {{data}}}]}""").RootElement);
}
