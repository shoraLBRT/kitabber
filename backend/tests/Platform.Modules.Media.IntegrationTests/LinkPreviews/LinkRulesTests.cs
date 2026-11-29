using System.Text;
using Microsoft.Extensions.Configuration;
using Platform.Modules.Media.LinkPreviews;

namespace Platform.Modules.Media.IntegrationTests.LinkPreviews;

/// <summary>
/// E06-10 (ADR-0138): the URL rules of a link, the oEmbed allow list with the player the server builds, and the parsing
/// of a page's head into plain text, without Docker and without the network.
/// </summary>
public sealed class LinkRulesTests
{
    private static readonly LinkPreviewSettings _settings = LinkPreviewSettings.Default;

    [Theory]
    [InlineData("https://example.org/a?b=c", "https://example.org/a?b=c")]
    [InlineData("http://example.org", "http://example.org/")]
    [InlineData("  https://Example.ORG/page#section  ", "https://example.org/page")]
    [InlineData("https://example.org:443/x", "https://example.org/x")]
    [InlineData("https://93.184.216.34/", "https://93.184.216.34/")]
    public void AnAbsoluteHttpLinkIsKeptWithoutItsFragment(string value, string expected) =>
        Assert.Equal(expected, LinkUrls.Parse(value, _settings)?.AbsoluteUri);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("example.org")]
    [InlineData("/relative")]
    [InlineData("ftp://example.org/")]
    [InlineData("file:///etc/passwd")]
    [InlineData("gopher://example.org/")]
    [InlineData("javascript:alert(1)")]
    [InlineData("https://user:secret@example.org/")]
    [InlineData("https://user@example.org/")]
    [InlineData("http://example.org:8080/")]
    [InlineData("http://example.org:22/")]
    [InlineData("http://127.0.0.1/")]
    [InlineData("http://2130706433/")]
    [InlineData("http://0x7f.1/")]
    [InlineData("http://0177.0.0.1/")]
    [InlineData("http://0.0.0.0/")]
    [InlineData("http://10.1.2.3/")]
    [InlineData("http://169.254.169.254/latest/meta-data/")]
    [InlineData("http://[::1]/")]
    [InlineData("http://[::ffff:127.0.0.1]/")]
    [InlineData("http://[::ffff:a9fe:a9fe]/")]
    [InlineData("http://[fd00::1]/")]
    [InlineData("http://[fe80::1]/")]
    [InlineData("http://[64:ff9b::7f00:1]/")]
    public void ALinkThatBreaksARuleIsRefused(string? value) => Assert.Null(LinkUrls.Parse(value, _settings));

    [Fact]
    public void ALinkLongerThanTheLimitIsRefused() =>
        Assert.Null(LinkUrls.Parse("https://example.org/" + new string('a', LinkUrls.MaxLength), _settings));

    [Fact]
    public void AnotherPortIsAllowedOnlyBySettings()
    {
        var settings = LinkPreviewSettings.Read(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [LinkPreviewSettings.AllowedPortsKey] = "443, 8443" })
            .Build());

        Assert.NotNull(LinkUrls.Parse("https://example.org:8443/", settings));
        Assert.Null(LinkUrls.Parse("http://example.org/", settings));
    }

    [Theory]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ&t=1", "youtube", "https://www.youtube-nocookie.com/embed/dQw4w9WgXcQ")]
    [InlineData("https://youtu.be/dQw4w9WgXcQ", "youtube", "https://www.youtube-nocookie.com/embed/dQw4w9WgXcQ")]
    [InlineData("https://m.youtube.com/shorts/dQw4w9WgXcQ", "youtube", "https://www.youtube-nocookie.com/embed/dQw4w9WgXcQ")]
    [InlineData("https://vimeo.com/76979871", "vimeo", "https://player.vimeo.com/video/76979871?dnt=1")]
    [InlineData("https://x.com/someone/status/1234567890", "x", null)]
    [InlineData("https://twitter.com/someone/status/1234567890", "x", null)]
    public void AProviderOfTheAllowListIsAskedAtItsFixedEndpoint(string link, string provider, string? embed)
    {
        var match = OEmbedProviders.Match(new Uri(link));

        Assert.NotNull(match);
        Assert.Equal((provider, embed), (match.Name, match.EmbedUrl));
        Assert.Contains("url=" + Uri.EscapeDataString(new Uri(link).AbsoluteUri), match.Endpoint.Query, StringComparison.Ordinal);
        Assert.Equal(Uri.UriSchemeHttps, match.Endpoint.Scheme);
    }

    [Theory]
    [InlineData("https://www.youtube.com/watch?v=%22%3E%3Cscript%3E")]
    [InlineData("https://www.youtube.com/@channel")]
    [InlineData("https://youtube.com.evil.example/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://vimeo.com/channels/staffpicks")]
    [InlineData("https://t.me/durov/1")]
    [InlineData("https://example.org/watch?v=dQw4w9WgXcQ")]
    public void AnyOtherLinkHasNoOEmbedProvider(string link) => Assert.Null(OEmbedProviders.Match(new Uri(link)));

    [Fact]
    public void APageHeadGivesOpenGraphAsPlainText()
    {
        const string html = """
            <!doctype html><html><head>
            <title>Fallback</title>
            <meta property="og:title" content="Hello &amp; &lt;b&gt;world&lt;/b&gt;">
            <meta content='About   the
              page' name="description">
            <meta property=og:site_name content=Example>
            <meta property="og:image" content="/img/card.png">
            <link rel="alternate" type="application/json+oembed" href="http://10.0.0.1/oembed">
            <script>document.write('<meta property="og:title" content="script">')</script>
            </head><body><meta property="og:description" content="from the body"></body></html>
            """;

        var preview = PreviewParsing.FromHtml(new Uri("https://example.org/post/1"), html);

        Assert.Equal("Hello & <b>world</b>", preview.Title);
        Assert.Equal("About the page", preview.Description);
        Assert.Equal("Example", preview.SiteName);
        Assert.Equal("https://example.org/img/card.png", preview.ImageUrl);
        Assert.Equal(("example.org", null, null), (preview.Host, preview.Provider, preview.EmbedUrl));
    }

    [Fact]
    public void WithoutOpenGraphTheTitleTagIsTakenAndAScriptImageIsDropped()
    {
        const string html = "<head><TITLE>Plain\u0007 title</TITLE><meta property=\"og:image\" content=\"javascript:alert(1)\"></head>";

        var preview = PreviewParsing.FromHtml(new Uri("https://example.org/"), html);

        Assert.Equal("Plain title", preview.Title);
        Assert.Null(preview.ImageUrl);
        Assert.Null(preview.Description);
    }

    [Fact]
    public void ALongTitleIsCut()
    {
        var preview = PreviewParsing.FromHtml(
            new Uri("https://example.org/"), $"<title>{new string('я', PreviewParsing.MaxTitle + 50)}</title>");

        Assert.Equal(PreviewParsing.MaxTitle, preview.Title!.Length);
        Assert.EndsWith("…", preview.Title, StringComparison.Ordinal);
    }

    [Fact]
    public void AnOEmbedAnswerKeepsOnlyItsSafeFields()
    {
        var url = new Uri("https://www.youtube.com/watch?v=dQw4w9WgXcQ");
        var json = """
            {"type":"video","title":"Clip","author_name":"Author","provider_name":"YouTube",
             "thumbnail_url":"https://i.ytimg.com/vi/dQw4w9WgXcQ/hqdefault.jpg",
             "html":"<iframe src=\"https://evil.example/\"></iframe><script>alert(1)</script>"}
            """;

        var preview = PreviewParsing.FromOEmbed(url, OEmbedProviders.Match(url)!, Encoding.UTF8.GetBytes(json));

        Assert.NotNull(preview);
        Assert.Equal(
            ("Clip", "Author", "YouTube", "https://i.ytimg.com/vi/dQw4w9WgXcQ/hqdefault.jpg"),
            (preview.Title, preview.AuthorName, preview.SiteName, preview.ImageUrl));
        Assert.Equal(("youtube", "https://www.youtube-nocookie.com/embed/dQw4w9WgXcQ"), (preview.Provider, preview.EmbedUrl));
        Assert.DoesNotContain("evil", preview.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void APageInWindows1251IsDecodedByItsMetaCharset()
    {
        var encoding = CodePagesEncoding();
        var bytes = encoding.GetBytes("<head><meta charset=\"windows-1251\"><title>Привет</title></head>");

        Assert.Equal("Привет", PreviewParsing.FromHtml(new Uri("https://example.org/"), PreviewParsing.Decode(bytes, null)).Title);
    }

    private static Encoding CodePagesEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(1251);
    }
}
