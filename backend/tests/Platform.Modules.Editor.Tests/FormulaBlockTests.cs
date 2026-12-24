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

    [Fact]
    public void TheNumberOfFormulaBlocksIsLimited()
    {
        var most = Enumerable.Repeat("x", FormulaBlocks.MaxCount).ToArray();

        Assert.True(Validate(most).IsValid);
        var error = Assert.Single(Validate([.. most, "x"]).Errors);
        Assert.Equal($"blocks[{FormulaBlocks.MaxCount}].data.latex", error.Path);
        Assert.Contains("до 200 блоков «Формула», вместе до 20000 символов", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheLengthOfAllFormulaBlocksTogetherIsLimited()
    {
        var most = Enumerable
            .Repeat(new string('x', BlockSchemas.FormulaMaxLength), FormulaBlocks.MaxTotalLength / BlockSchemas.FormulaMaxLength)
            .ToArray();

        Assert.True(Validate(most).IsValid);
        Assert.Equal($"blocks[{most.Length}].data.latex", Assert.Single(Validate([.. most, "x"]).Errors).Path);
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

    private BlockDocumentResult Validate(string[] sources) => _validator.Validate(JsonSerializer.SerializeToElement(new
    {
        version = 1,
        blocks = sources.Select((latex, index) => new { id = $"f{index}", type = "formula", data = new { latex } }),
    }));

    private BlockDocumentResult Validate(object data) => Validate(JsonSerializer.Serialize(data));

    private BlockDocumentResult Validate(string data) =>
        _validator.Validate(JsonDocument.Parse($$"""{"version": 1, "blocks": [{"id": "f1", "type": "formula", "data": {{data}}}]}""").RootElement);
}
