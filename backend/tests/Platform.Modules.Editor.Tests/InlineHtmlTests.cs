using System.Text.RegularExpressions;
using Platform.Modules.Editor.Blocks;

namespace Platform.Modules.Editor.Tests;

/// <summary>The allow list of inline HTML (ADR-0023) against XSS vectors and the formatting the editor offers.</summary>
public sealed partial class InlineHtmlTests
{
    private readonly InlineHtml _html = new();

    /// <summary>
    /// XSS vectors after the OWASP filter evasion cheat sheet: scripts, event handlers, dangerous schemes (also
    /// encoded and split), embedded documents, SVG and MathML, styles, forms, broken markup.
    /// </summary>
    public static TheoryData<string> Vectors() =>
    [
        "<script>alert(1)</script>",
        "<SCRIPT SRC=https://evil.test/x.js></SCRIPT>",
        "<scr<script>ipt>alert(1)</script>",
        "<img src=x onerror=alert(1)>",
        "<IMG SRC=\"javascript:alert('XSS');\">",
        "<svg onload=alert(1)>",
        "<svg><script>alert(1)</script></svg>",
        "<math><mtext><table><mglyph><style><img src=x onerror=alert(1)>",
        "<body onload=alert(1)>",
        "<iframe src=\"javascript:alert(1)\"></iframe>",
        "<object data=\"data:text/html;base64,PHNjcmlwdD5hbGVydCgxKTwvc2NyaXB0Pg==\"></object>",
        "<embed src=\"https://evil.test/x.swf\">",
        "<a href=\"javascript:alert(1)\">x</a>",
        "<a href=\"JaVaScRiPt:alert(1)\">x</a>",
        "<a href=\"jav&#x09;ascript:alert(1)\">x</a>",
        "<a href=\"&#106;&#97;&#118;&#97;&#115;&#99;&#114;&#105;&#112;&#116;&#58;alert(1)\">x</a>",
        "<a href=\"data:text/html,<script>alert(1)</script>\">x</a>",
        "<a href=\"vbscript:msgbox(1)\">x</a>",
        "<a href=\"https://ok.test/\" onclick=\"alert(1)\" onmouseover=\"alert(1)\">x</a>",
        "<a href=\"https://ok.test/\" style=\"position:fixed;top:0;left:0;width:100%;height:100%\">x</a>",
        "<b onmouseover=alert(1)>x</b>",
        "<mark style=\"background:url(javascript:alert(1))\">x</mark>",
        "<div style=\"width: expression(alert(1))\">x</div>",
        "<style>@import 'https://evil.test/x.css';</style>",
        "<link rel=stylesheet href=https://evil.test/x.css>",
        "<meta http-equiv=\"refresh\" content=\"0;url=javascript:alert(1)\">",
        "<base href=\"javascript:alert(1)//\">",
        "<form action=\"javascript:alert(1)\"><input type=submit></form>",
        "<details open ontoggle=alert(1)>",
        "<video><source onerror=alert(1)></video>",
        "<<script>alert(1)//<</script>",
        "<a href=\"https://ok.test/\"><img src=x onerror=alert(1)></a>",
        "<noscript><p title=\"</noscript><img src=x onerror=alert(1)>\"></noscript>",
        "<template><script>alert(1)</script></template>",
        "\"><script>alert(1)</script>",
    ];

    [Theory]
    [MemberData(nameof(Vectors))]
    public void NeutralisesXssVectors(string vector)
    {
        var clean = _html.Clean(vector);

        // Only allowed elements remain as markup; a link has only href (http, https, mailto) and rel. Anything else
        // is left at most as encoded text, which a browser shows and does not run.
        foreach (Match tag in Tag().Matches(clean))
        {
            Assert.Contains(tag.Groups["name"].Value.ToLowerInvariant(), InlineHtml.AllowedTags);
            foreach (Match attribute in Attribute().Matches(tag.Groups["attributes"].Value))
            {
                var name = attribute.Groups["name"].Value.ToLowerInvariant();
                Assert.Contains(name, (string[])["href", "rel"]);
                if (name == "href")
                {
                    var scheme = new Uri(attribute.Groups["value"].Value).Scheme;
                    Assert.Contains(scheme, InlineHtml.AllowedSchemes);
                }
            }
        }

        Assert.DoesNotContain("<script", clean, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void KeepsTheEditorFormatting()
    {
        var clean = _html.Clean("<b>bold</b> <i>italic</i> <mark class=\"cdx-marker\">marked</mark><br>"
            + "<strong>s</strong> <em>e</em> <a href=\"https://example.test/page?q=1\" target=\"_blank\">link</a>");

        Assert.Equal("<b>bold</b> <i>italic</i> <mark>marked</mark><br><strong>s</strong> <em>e</em> "
            + "<a href=\"https://example.test/page?q=1\" rel=\"nofollow ugc noopener noreferrer\">link</a>", clean);
    }

    [Fact]
    public void UnwrapsOtherElementsAndKeepsTheirText()
    {
        Assert.Equal("Title and text", _html.Clean("<h1>Title</h1> <div><span>and</span> text</div>"));
    }

    [Fact]
    public void EncodesPlainText()
    {
        Assert.Equal("a &lt; b &amp; c", _html.Clean("a < b & c"));
    }

    // E05-21, ADR-0148: a mention keeps the blog's id alone; the text and the address the client sent are dropped.
    [Fact]
    public void KeepsOnlyTheIdOfAMention()
    {
        const string id = "0198c0de-1111-7222-8333-944455556666";
        Assert.Equal($"Привет, <a data-mention=\"{id}\"></a>!",
            _html.Clean($"Привет, <a data-mention=\"{id.ToUpperInvariant()}\" href=\"https://evil.test/\" "
                + "onclick=\"alert(1)\">@Админ <b>сайта</b></a>!"));
        Assert.True(InlineHtml.HasText(_html.Clean($"<a data-mention=\"{id}\">@x</a>")));
    }

    [Fact]
    public void DropsAMentionThatIsNotAnId()
    {
        Assert.Equal("<a href=\"https://example.test/\" rel=\"nofollow ugc noopener noreferrer\">x</a> y",
            _html.Clean("<a data-mention=\"../admin\" href=\"https://example.test/\">x</a> <a data-mention=\"1\">y</a>"));
    }

    // E05-27, ADR-0152: a footnote marker keeps its id alone; its text, other attributes and a number the client wrote go.
    [Fact]
    public void KeepsOnlyTheIdOfAFootnoteMarker()
    {
        const string id = "0198c0de-1111-7222-8333-944455556666";
        Assert.Equal($"Слово<sup data-footnote=\"{id}\"></sup>.",
            _html.Clean($"Слово<sup data-footnote=\"{id.ToUpperInvariant()}\" data-mention=\"{id}\" "
                + "onclick=\"alert(1)\" class=\"x\">[1]<script>alert(1)</script></sup>."));
        Assert.False(InlineHtml.HasText(_html.Clean($"<sup data-footnote=\"{id}\"></sup>")));
    }

    [Fact]
    public void UnwrapsASupThatIsNotAMarker()
    {
        Assert.Equal("x2 y", _html.Clean("x<sup>2</sup> y<sup data-footnote=\"1\"></sup>"));
    }

    [Fact]
    public void ALinkCannotBeAFootnoteMarker()
    {
        Assert.Equal("<a href=\"https://example.test/\" rel=\"nofollow ugc noopener noreferrer\">x</a>",
            _html.Clean("<a href=\"https://example.test/\" data-footnote=\"0198c0de-1111-7222-8333-944455556666\">x</a>"));
    }

    [Fact]
    public void KeepsMailLinks()
    {
        Assert.Equal("<a href=\"mailto:someone@example.test\" rel=\"nofollow ugc noopener noreferrer\">mail</a>",
            _html.Clean("<a href=\"mailto:someone@example.test\">mail</a>"));
    }

    [GeneratedRegex(@"<\s*/?\s*(?<name>[a-zA-Z][a-zA-Z0-9]*)(?<attributes>[^>]*)>")]
    private static partial Regex Tag();

    [GeneratedRegex(@"(?<name>[^\s=/""']+)(\s*=\s*""(?<value>[^""]*)"")?")]
    private static partial Regex Attribute();
}
