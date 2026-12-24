using System.Text.Json;
using Platform.Modules.Editor.Blocks;
using Platform.Modules.Editor.Contracts;

namespace Platform.Modules.Editor.Tests;

/// <summary>
/// Formulas in the line of a text (E05-26b, ADR-0151): the allow list keeps the LaTeX source alone, as text; a drawing or
/// any other markup from a client is never stored, and a document holds a bounded number of them.
/// </summary>
public sealed class InlineFormulaTests
{
    private readonly InlineHtml _html = new();
    private readonly BlockDocumentValidator _validator = new(BlockSchemas.All(new InlineHtml()));

    [Theory]
    [InlineData("Энергия <span data-formula=\"\">E = mc^2</span>, где", "Энергия <span data-formula=\"\">E = mc^2</span>, где")]
    [InlineData("<b>a <span data-formula>x &lt; y &amp; z</span></b>", "<b>a <span data-formula=\"\">x &lt; y &amp; z</span></b>")]
    [InlineData("<span data-formula=\"\"> \\frac{1}\n{2} </span>", "<span data-formula=\"\">\\frac{1} {2}</span>")]
    public void KeepsTheSourceAsText(string html, string expected)
    {
        Assert.Equal(expected, _html.Clean(html));
        Assert.Equal(expected, _html.Clean(_html.Clean(html)));
    }

    [Theory]
    // Everything but the source goes: attributes, markup inside, a drawing the client sends, scripts with their content.
    [InlineData("<span data-formula=\"&lt;img src=x&gt;\" class=\"x\" style=\"position:fixed\" onclick=\"alert(1)\">x</span>", "<span data-formula=\"\">x</span>")]
    [InlineData("<span data-formula=\"\" href=\"https://evil.test/\" data-mention=\"1\">x</span>", "<span data-formula=\"\">x</span>")]
    [InlineData("<span data-formula=\"\"><b>x</b><a href=\"https://evil.test/\">y</a></span>", "<span data-formula=\"\">xy</span>")]
    [InlineData("<span data-formula=\"\"><script>alert(1)</script><img src=x onerror=alert(1)>x</span>", "<span data-formula=\"\">x</span>")]
    [InlineData("<span data-formula=\"\"><span data-formula=\"\">x</span>y</span>", "<span data-formula=\"\">xy</span>")]
    // Without a source, or without the attribute, there is no formula.
    [InlineData("a<span data-formula=\"\"><math><mi>x</mi></math></span>b", "ab")]
    [InlineData("a<span data-formula=\"\"> </span>b", "a b")]
    [InlineData("<span style=\"font-weight:700\">x <span><i>y</i></span></span>", "x <i>y</i>")]
    [InlineData("<b data-formula=\"\">x</b>", "<b>x</b>")]
    // The commands KaTeX refuses are text here; the site's server refuses to draw them.
    [InlineData("<span data-formula=\"\">\\href{javascript:alert(1)}{x}</span>", "<span data-formula=\"\">\\href{javascript:alert(1)}{x}</span>")]
    [InlineData("<span data-formula=\"\">&lt;script&gt;alert(1)&lt;/script&gt;</span>", "<span data-formula=\"\">&lt;script&gt;alert(1)&lt;/script&gt;</span>")]
    public void KeepsNothingElse(string html, string expected) => Assert.Equal(expected, _html.Clean(html));

    [Fact]
    public void AFormulaIsTextAReaderSees()
    {
        Assert.True(InlineHtml.HasText("<span data-formula=\"\">x</span>"));
        Assert.Equal(3, InlineHtml.TextLength("<span data-formula=\"\">x&lt;y</span>"));
    }

    [Fact]
    public void TheLongestFormulaIsAcceptedAndALongerOneIsRefused()
    {
        Assert.True(Validate(Paragraph(Formula(new string('x', InlineFormulas.MaxLength)))).IsValid);

        var refused = Validate(Paragraph("a"), Paragraph(Formula(new string('x', InlineFormulas.MaxLength + 1))));
        Assert.Equal("blocks[1].data.text", Assert.Single(refused.Errors).Path);
    }

    [Fact]
    public void TheNumberOfFormulasIsCountedOverTheWholeDocument()
    {
        var most = string.Concat(Enumerable.Repeat(Formula("x"), InlineFormulas.MaxCount - 1));

        Assert.True(Validate(Paragraph(most), List("a", Formula("x"))).IsValid);
        Assert.Equal(
            "blocks[1].data.items[1]",
            Assert.Single(Validate(Paragraph(most), List(Formula("x"), Formula("x"))).Errors).Path);
        Assert.Equal(
            "blocks[1].data.content[0][1]",
            Assert.Single(Validate(Paragraph(most), Table(Formula("x"), Formula("x"))).Errors).Path);
    }

    [Fact]
    public void TheLengthOfAllSourcesTogetherIsLimited()
    {
        var full = Enumerable.Repeat(Paragraph(Formula(new string('x', InlineFormulas.MaxLength))), InlineFormulas.MaxTotalLength / InlineFormulas.MaxLength).ToArray();

        Assert.True(Validate(full).IsValid);
        Assert.Single(Validate([.. full, Paragraph(Formula("x"))]).Errors);
    }

    [Fact]
    public void MarkupInACodeBlockIsNotAFormula()
    {
        var code = string.Concat(Enumerable.Repeat(Formula("x"), InlineFormulas.MaxCount + 1));

        Assert.True(Validate(("code", new { code, language = "plain" })).IsValid);
    }

    private static string Formula(string source) => $"<span data-formula=\"\">{source}</span>";

    private static (string Type, object Data) Paragraph(string text) => ("paragraph", new { text });

    private static (string Type, object Data) List(params string[] items) => ("list", new { style = "unordered", items });

    private static (string Type, object Data) Table(params string[] cells) => ("table", new { withHeadings = false, content = new[] { cells } });

    private BlockDocumentResult Validate(params (string Type, object Data)[] blocks) =>
        _validator.Validate(JsonSerializer.SerializeToElement(new
        {
            version = 1,
            blocks = blocks.Select((block, index) => new { id = $"b{index}", type = block.Type, data = block.Data }),
        }));
}
