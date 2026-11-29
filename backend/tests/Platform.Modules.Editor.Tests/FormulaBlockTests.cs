using System.Text.Json;
using Platform.Modules.Editor.Blocks;
using Platform.Modules.Editor.Contracts;

namespace Platform.Modules.Editor.Tests;

/// <summary>
/// The schema of the «Формула» block (E05-26, ADR-0151): LaTeX source kept as plain text, never HTML; what the site's
/// server draws from it is never stored.
/// </summary>
public sealed class FormulaBlockTests
{
    private readonly BlockDocumentValidator _validator = new(BlockSchemas.All(new InlineHtml()));

    [Fact]
    public void TheSourceIsKeptAsTyped()
    {
        const string latex = "\\begin{aligned}\n  a &= b + c \\\\\n  x &< y\n\\end{aligned}";

        var result = Validate(new { latex });

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        Assert.Equal(latex, result.Document!["blocks"]![0]!["data"]!["latex"]!.GetValue<string>());
    }

    [Fact]
    public void MarkupIsKeptAsTextNotCleanedAsHtml()
    {
        const string latex = "<script>alert(1)</script> \\href{javascript:alert(1)}{x}";

        var result = Validate(new { latex });

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        Assert.Equal(latex, result.Document!["blocks"]![0]!["data"]!["latex"]!.GetValue<string>());
    }

    [Fact]
    public void TheLongestSourceIsAccepted()
    {
        Assert.True(Validate(new { latex = new string('x', BlockSchemas.FormulaMaxLength) }).IsValid);
    }

    [Fact]
    public void ASourceLongerThanTheLimitIsRefused()
    {
        var result = Validate(new { latex = new string('x', BlockSchemas.FormulaMaxLength + 1) });

        Assert.Contains(result.Errors, e => e.Path == "blocks[0].data.latex");
    }

    [Theory]
    [InlineData("""{}""", "blocks[0].data.latex")]
    [InlineData("""{"latex": 1}""", "blocks[0].data.latex")]
    // The drawing is the site's server's, made on every reading; a client never stores one.
    [InlineData("""{"latex": "x", "html": "<math></math>"}""", "blocks[0].data.html")]
    public void ABlockOutsideTheSchemaIsRefused(string data, string path)
    {
        var result = Validate(data);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Path == path);
    }

    private BlockDocumentResult Validate(object data) => Validate(JsonSerializer.Serialize(data));

    private BlockDocumentResult Validate(string data) =>
        _validator.Validate(JsonDocument.Parse($$"""{"version": 1, "blocks": [{"id": "f1", "type": "formula", "data": {{data}}}]}""").RootElement);
}
