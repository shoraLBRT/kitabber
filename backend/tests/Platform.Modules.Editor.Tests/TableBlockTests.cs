using System.Text.Json;
using Platform.Modules.Editor.Blocks;
using Platform.Modules.Editor.Contracts;

namespace Platform.Modules.Editor.Tests;

/// <summary>
/// The schema of the «Таблица» block (E05-28, ADR-0153): a heading-row flag and rows of cells in inline HTML, cleaned
/// as a paragraph's text; every row has the same number of cells, within the limits of columns, rows and text.
/// </summary>
public sealed class TableBlockTests
{
    private readonly BlockDocumentValidator _validator = new(BlockSchemas.All(new InlineHtml()));

    [Fact]
    public void CellsKeepTheirInlineMarkupAndTheHeadingFlag()
    {
        var result = Validate("table", """{"withHeadings": true, "content": [["<b>Город</b>", "Жители"], ["<i>Казань</i>", "1,3 <mark>млн</mark>"]]}""");

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        var data = result.Document!["blocks"]![0]!["data"]!;
        Assert.True(data["withHeadings"]!.GetValue<bool>());
        Assert.Equal("<b>Город</b>", data["content"]![0]![0]!.GetValue<string>());
        Assert.Equal("1,3 <mark>млн</mark>", data["content"]![1]![1]!.GetValue<string>());
    }

    [Fact]
    public void WithoutTheFlagTheTableHasNoHeadingRow()
    {
        var result = Validate("table", """{"content": [["a"]]}""");

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        Assert.False(result.Document!["blocks"]![0]!["data"]!["withHeadings"]!.GetValue<bool>());
    }

    [Fact]
    public void RawHtmlOfACellIsCleanedAsInAParagraph()
    {
        const string text = """<script>alert(1)</script><img src=x onerror=alert(1)><b onclick="x()">да</b><table><tr><td>в</td></tr></table>""";
        var paragraph = Validate("paragraph", JsonSerializer.Serialize(new { text }));

        var result = Validate(new { content = (string[][])[[text]] });

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        var cleaned = result.Document!["blocks"]![0]!["data"]!["content"]![0]![0]!.GetValue<string>();
        Assert.Equal(paragraph.Document!["blocks"]![0]!["data"]!["text"]!.GetValue<string>(), cleaned);
        Assert.DoesNotContain("<script", cleaned, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onerror", cleaned, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<table", cleaned, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AFootnoteMarkerInACellGoes()
    {
        const string cell = """Факт<sup data-footnote="0198c0de-1111-7222-8333-944455556661"></sup>""";

        var result = Validate(new { content = (string[][])[[cell]] });

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        Assert.Equal("Факт", result.Document!["blocks"]![0]!["data"]!["content"]![0]![0]!.GetValue<string>());
    }

    [Fact]
    public void TheLargestTableIsAccepted()
    {
        var content = Enumerable.Range(0, BlockSchemas.TableMaxRows)
            .Select(_ => Enumerable.Repeat("x", BlockSchemas.TableMaxColumns).ToArray())
            .ToArray();

        var result = Validate(new { content });

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
    }

    [Theory]
    [InlineData("""{"content": []}""", "blocks[0].data.content")]
    [InlineData("""{"content": "a"}""", "blocks[0].data.content")]
    [InlineData("""{"content": [[]]}""", "blocks[0].data.content[0]")]
    [InlineData("""{"content": [["a", "b"], ["c"]]}""", "blocks[0].data.content[1]")]
    [InlineData("""{"content": [["a"], "b"]}""", "blocks[0].data.content[1]")]
    [InlineData("""{"content": [["a", 1]]}""", "blocks[0].data.content[0][1]")]
    [InlineData("""{"content": [["a"]], "withHeadings": "yes"}""", "blocks[0].data.withHeadings")]
    [InlineData("""{"content": [["a"]], "stretched": true}""", "blocks[0].data.stretched")]
    [InlineData("""{"withHeadings": true}""", "blocks[0].data.content")]
    public void ATableOutsideTheSchemaIsRefused(string data, string path)
    {
        var result = Validate("table", data);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Path == path);
    }

    [Fact]
    public void TooManyColumnsAreRefused()
    {
        var row = Enumerable.Repeat("x", BlockSchemas.TableMaxColumns + 1).ToArray();

        var result = Validate(new { content = (string[][])[row] });

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Path == "blocks[0].data.content[0]");
    }

    [Fact]
    public void TooManyRowsAreRefused()
    {
        var content = Enumerable.Range(0, BlockSchemas.TableMaxRows + 1).Select(_ => (string[])["x"]).ToArray();

        var result = Validate(new { content });

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Path == "blocks[0].data.content");
    }

    [Fact]
    public void TooMuchTextInAllTheCellsIsRefused()
    {
        // Markup does not count: each cell has 1000 characters a reader sees, so 21 of them are over the limit.
        var cell = $"<b>{new string('я', 1000)}</b>";
        var content = Enumerable.Range(0, (BlockSchemas.TableMaxTextLength / 1000) + 1).Select(_ => (string[])[cell]).ToArray();

        var result = Validate(new { content });

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Path == "blocks[0].data.content");
    }

    [Fact]
    public void ATableOfEmptyCellsShowsNothing()
    {
        var schema = BlockSchemas.V1(new InlineHtml()).Blocks["table"];
        var empty = Validate("table", """{"content": [["", "<br>"]]}""").Document!["blocks"]![0]!["data"]!.AsObject();
        var filled = Validate("table", """{"content": [["", "a"]]}""").Document!["blocks"]![0]!["data"]!.AsObject();

        Assert.False(schema.HasContent(empty));
        Assert.True(schema.HasContent(filled));
    }

    private BlockDocumentResult Validate(object data) => Validate("table", JsonSerializer.Serialize(data));

    private BlockDocumentResult Validate(string type, string data) =>
        _validator.Validate(JsonDocument.Parse($$"""{"version": 1, "blocks": [{"id": "t1", "type": "{{type}}", "data": {{data}}}]}""").RootElement);
}
