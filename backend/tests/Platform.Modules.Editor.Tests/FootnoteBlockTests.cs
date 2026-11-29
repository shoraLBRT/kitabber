using System.Text.Json;
using System.Text.Json.Nodes;
using Platform.Modules.Editor.Blocks;
using Platform.Modules.Editor.Contracts;

namespace Platform.Modules.Editor.Tests;

/// <summary>
/// Footnotes and the list of sources (E05-27, ADR-0152): markers in the text, their entries in the one footnotes block
/// at the end; the document is put right on every save, numbers are never stored.
/// </summary>
public sealed class FootnoteBlockTests
{
    private const string A = "0198c0de-1111-7222-8333-944455556661";
    private const string B = "0198c0de-1111-7222-8333-944455556662";
    private const string C = "0198c0de-1111-7222-8333-944455556663";

    private readonly BlockDocumentValidator _validator = new(BlockSchemas.All(new InlineHtml()));

    [Fact]
    public void EntriesFollowTheOrderOfTheirFirstMarkers()
    {
        var result = Validate(
            Paragraph("p1", $"Раз{Marker(B)}, два{Marker(A)} и снова{Marker(B)}."),
            Notes(Entry(A, "Первая", "https://example.test/a"), Entry(B, "Вторая")));

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        var items = Items(result);
        Assert.Equal([B, A], items.Select(i => i!["id"]!.GetValue<string>()));
        Assert.Equal("https://example.test/a", items[1]!["url"]!.GetValue<string>());
        Assert.Equal(string.Empty, items[0]!["url"]!.GetValue<string>());
        Assert.Equal($"Раз{Marker(B)}, два{Marker(A)} и снова{Marker(B)}.", Text(result, 0));
    }

    [Fact]
    public void MarkersInAnyTextFieldCount()
    {
        var result = Validate(
            """{"id": "l1", "type": "list", "data": {"style": "ordered", "items": ["x<sup data-footnote=\"%B%\"></sup>"]}}""".Replace("%B%", B),
            """{"id": "q1", "type": "quote", "data": {"text": "q", "caption": "c<sup data-footnote=\"%A%\"></sup>"}}""".Replace("%A%", A),
            Notes(Entry(A, "a"), Entry(B, "b")));

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        Assert.Equal([B, A], Items(result).Select(i => i!["id"]!.GetValue<string>()));
    }

    [Fact]
    public void AnUnusedEntryAndAMarkerWithoutAnEntryGo()
    {
        var result = Validate(
            Paragraph("p1", $"Есть{Marker(A)}, нет{Marker(C)}."),
            Notes(Entry(A, "a"), Entry(B, "не используется")));

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        Assert.Equal([A], Items(result).Select(i => i!["id"]!.GetValue<string>()));
        Assert.Equal($"Есть{Marker(A)}, нет.", Text(result, 0));
    }

    [Fact]
    public void TheFootnotesBlockIsMovedToTheEnd()
    {
        var result = Validate(Notes(Entry(A, "a")), Paragraph("p1", $"x{Marker(A)}"), Paragraph("p2", "y"));

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        var blocks = result.Document!["blocks"]!.AsArray();
        Assert.Equal(["paragraph", "paragraph", "footnotes"], blocks.Select(b => b!["type"]!.GetValue<string>()));
    }

    [Fact]
    public void AFootnotesBlockWithoutMarkersGoes()
    {
        var result = Validate(Paragraph("p1", "x"), Notes(Entry(A, "a")));

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        Assert.Single(result.Document!["blocks"]!.AsArray());
    }

    [Fact]
    public void MarkersWithoutAFootnotesBlockGo()
    {
        var result = Validate(Paragraph("p1", $"x{Marker(A)}"));

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        Assert.Equal("x", Text(result, 0));
    }

    [Fact]
    public void AMarkerInACodeBlockIsTextNotAMarker()
    {
        var code = JsonSerializer.Serialize(new { id = "c1", type = "code", data = new { code = Marker(A) } });

        var result = Validate(code, Notes(Entry(A, "a")));

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        Assert.Single(result.Document!["blocks"]!.AsArray());
        Assert.Equal(Marker(A), result.Document!["blocks"]![0]!["data"]!["code"]!.GetValue<string>());
    }

    [Fact]
    public void TheTextOfAFootnoteIsCleanedAndHoldsNoMarkers()
    {
        var result = Validate(
            Paragraph("p1", $"x{Marker(A)}"),
            Notes(Entry(A, $"<b>Книга</b>{Marker(B)}<script>alert(1)</script> <a href=\"https://example.test/\" onclick=\"x\">т. 2</a>")));

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        Assert.Equal("<b>Книга</b> <a href=\"https://example.test/\" rel=\"nofollow ugc noopener noreferrer\">т. 2</a>", Items(result)[0]!["text"]!.GetValue<string>());
    }

    [Fact]
    public void ANoteAloneIsNotContent()
    {
        var result = Validate(Paragraph("p1", Marker(A)), Notes(Entry(A, "Источник")));

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        Assert.False(_validator.HasContent(result.Document!));
    }

    [Fact]
    public void ASecondFootnotesBlockIsRefused()
    {
        var result = Validate(Paragraph("p1", Marker(A)), Notes(Entry(A, "a")), Notes(Entry(B, "b"), "n2"));

        Assert.Contains(result.Errors, e => e.Path == "blocks[2].type");
    }

    [Theory]
    [InlineData("""{"items": [{"id": "1", "text": "a"}]}""", "blocks[1].data.items[0].id")]
    [InlineData("""{"items": [{"text": "a"}]}""", "blocks[1].data.items[0].id")]
    [InlineData("""{"items": [{"id": "%A%", "text": "a"}, {"id": "%A%", "text": "b"}]}""", "blocks[1].data.items[1].id")]
    [InlineData("""{"items": [{"id": "%A%", "text": "a", "url": "javascript:alert(1)"}]}""", "blocks[1].data.items[0].url")]
    [InlineData("""{"items": [{"id": "%A%", "text": "a", "url": "ftp://example.test/"}]}""", "blocks[1].data.items[0].url")]
    [InlineData("""{"items": [{"id": "%A%", "text": "a", "number": 1}]}""", "blocks[1].data.items[0].number")]
    [InlineData("""{"items": [{"id": "%A%", "text": 1}]}""", "blocks[1].data.items[0].text")]
    [InlineData("""{"items": {}}""", "blocks[1].data.items")]
    public void AnEntryOutsideTheSchemaIsRefused(string data, string path)
    {
        var result = Validate(Paragraph("p1", Marker(A)), $$"""{"id": "n1", "type": "footnotes", "data": {{data.Replace("%A%", A)}}}""");

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Path == path);
    }

    [Fact]
    public void TooLongATextIsRefused()
    {
        var result = Validate(Paragraph("p1", Marker(A)), Notes(Entry(A, new string('x', Footnotes.TextMaxLength + 1))));

        Assert.Contains(result.Errors, e => e.Path == "blocks[1].data.items[0].text");
    }

    [Fact]
    public void TooManyEntriesAreRefused()
    {
        var entries = Enumerable.Range(0, Footnotes.MaxItems + 1).Select(_ => Entry(Guid.NewGuid().ToString(), "a"));

        var result = Validate(Paragraph("p1", "x"), Notes([.. entries]));

        Assert.Contains(result.Errors, e => e.Path == "blocks[1].data.items");
    }

    private static string Marker(string id) => $"<sup data-footnote=\"{id}\"></sup>";

    private static string Paragraph(string id, string text) =>
        JsonSerializer.Serialize(new { id, type = "paragraph", data = new { text } });

    private static object Entry(string id, string text, string url = "") => new { id, text, url };

    private static string Notes(params object[] items) => Notes(items, "n1");

    private static string Notes(object item, string id) => Notes([item], id);

    private static string Notes(object[] items, string id) =>
        JsonSerializer.Serialize(new { id, type = "footnotes", data = new { items } });

    private static JsonArray Items(BlockDocumentResult result) =>
        result.Document!["blocks"]!.AsArray()[^1]!["data"]!["items"]!.AsArray();

    private static string Text(BlockDocumentResult result, int index) =>
        result.Document!["blocks"]![index]!["data"]!["text"]!.GetValue<string>();

    private BlockDocumentResult Validate(params string[] blocks) =>
        _validator.Validate(JsonDocument.Parse($$"""{"version": 1, "blocks": [{{string.Join(", ", blocks)}}]}""").RootElement);
}
