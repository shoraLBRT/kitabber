using System.Text.Json;
using Platform.Modules.Editor.Blocks;
using Platform.Modules.Editor.Contracts;

namespace Platform.Modules.Editor.Tests;

/// <summary>The schema of the «Код» block (E05-15, ADR-0145): plain text kept as typed and a language of the list.</summary>
public sealed class CodeBlockTests
{
    private readonly BlockDocumentValidator _validator = new(BlockSchemas.All(new InlineHtml()));

    [Fact]
    public void IndentationSpacesTabsAndBlankLinesAreKept()
    {
        const string code = "def f(x):\n    if x:\n\t\treturn  x   \n\n\n    return None\n";

        var result = Validate(new { code, language = "python" });

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        var data = result.Document!["blocks"]![0]!["data"]!;
        Assert.Equal(code, data["code"]!.GetValue<string>());
        Assert.Equal("python", data["language"]!.GetValue<string>());
    }

    [Fact]
    public void MarkupIsKeptAsTextNotCleanedAsHtml()
    {
        const string code = "<script>alert('x')</script>\n<b>&amp;</b>";

        var result = Validate(new { code, language = "xml" });

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        Assert.Equal(code, result.Document!["blocks"]![0]!["data"]!["code"]!.GetValue<string>());
    }

    [Fact]
    public void LineEndsBecomeLineFeedsAndControlCharactersAreDropped()
    {
        var result = Validate(new { code = "a\r\nb\rc\u0000d\u001be\tf" });

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        var data = result.Document!["blocks"]![0]!["data"]!;
        Assert.Equal("a\nb\ncde\tf", data["code"]!.GetValue<string>());
        Assert.Equal("plain", data["language"]!.GetValue<string>());
    }

    [Fact]
    public void TheLongestCodeIsAccepted()
    {
        var result = Validate(new { code = new string('x', BlockSchemas.CodeMaxLength) });

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
    }

    [Fact]
    public void CodeLongerThanTheLimitIsRefused()
    {
        var result = Validate(new { code = new string('x', BlockSchemas.CodeMaxLength + 1) });

        Assert.Contains(result.Errors, e => e.Path == "blocks[0].data.code");
    }

    [Theory]
    [InlineData("""{"code": "x", "language": "brainfuck"}""", "blocks[0].data.language")]
    [InlineData("""{"code": "x", "language": "Python"}""", "blocks[0].data.language")]
    [InlineData("""{"language": "python"}""", "blocks[0].data.code")]
    [InlineData("""{"code": 1}""", "blocks[0].data.code")]
    [InlineData("""{"code": "x", "html": "<b>x</b>"}""", "blocks[0].data.html")]
    public void ABlockOutsideTheSchemaIsRefused(string data, string path)
    {
        var result = Validate(data);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Path == path);
    }

    [Fact]
    public void EveryLanguageOfTheListIsAccepted()
    {
        foreach (var language in BlockSchemas.CodeLanguages)
        {
            Assert.True(Validate(new { code = "x", language }).IsValid, language);
        }
    }

    private BlockDocumentResult Validate(object data) => Validate(JsonSerializer.Serialize(data));

    private BlockDocumentResult Validate(string data) =>
        _validator.Validate(JsonDocument.Parse($$"""{"version": 1, "blocks": [{"id": "c1", "type": "code", "data": {{data}}}]}""").RootElement);
}
