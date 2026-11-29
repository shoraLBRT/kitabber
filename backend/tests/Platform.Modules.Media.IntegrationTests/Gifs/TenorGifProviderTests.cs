using System.Net;
using System.Net.Http;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Modules.Media.Gifs;

namespace Platform.Modules.Media.IntegrationTests.Gifs;

/// <summary>
/// E06-11 (ADR-0162): the Tenor adapter asks only its fixed API host, always with the strict content filter and the
/// key from the settings, reads its answer and downloads only from Tenor's media hosts. The network is a stub handler.
/// </summary>
public sealed class TenorGifProviderTests
{
    private const string _answer = """
        {
          "results": [
            {
              "id": "1234567",
              "content_description": "Кот машет лапой",
              "media_formats": {
                "gif": { "url": "https://media.tenor.com/abc/cat.gif", "dims": [498, 280], "size": 900000 },
                "tinygif": { "url": "https://media.tenor.com/abc/cat-tiny.gif", "dims": [220, 124], "size": 90000 }
              }
            },
            {
              "id": "evil",
              "media_formats": {
                "gif": { "url": "http://169.254.169.254/latest", "dims": [1, 1] },
                "tinygif": { "url": "https://media.tenor.com/x/tiny.gif", "dims": [1, 1] }
              }
            },
            { "id": "no-formats" }
          ],
          "next": "CAgQAA"
        }
        """;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ASearchGoesToTheApiHostWithTheStrictFilterAndTheKey()
    {
        var handler = new StubHandler(_ => Json(_answer));
        var provider = Provider(handler, "secret-key");

        var page = await provider.SearchAsync("кот", "CAQQAA", 24, Ct);

        var request = Assert.Single(handler.Requests);
        Assert.Equal("https", request.Scheme);
        Assert.Equal(TenorGifProvider.ApiHost, request.Host);
        Assert.Equal("/v2/search", request.AbsolutePath);
        var query = QueryOf(request);
        Assert.Equal("high", query["contentfilter"]);
        Assert.Equal("secret-key", query["key"]);
        Assert.Equal("кот", query["q"]);
        Assert.Equal("CAQQAA", query["pos"]);
        Assert.Equal("24", query["limit"]);
        Assert.Equal("gif,tinygif", query["media_filter"]);

        Assert.NotNull(page);
        var gif = Assert.Single(page.Items);
        Assert.Equal("1234567", gif.Id);
        Assert.Equal("Кот машет лапой", gif.Title);
        Assert.Equal(new Uri("https://media.tenor.com/abc/cat-tiny.gif"), gif.Preview);
        Assert.Equal(new Uri("https://media.tenor.com/abc/cat.gif"), gif.Original);
        Assert.Equal((498, 280), (gif.Width, gif.Height));
        Assert.Equal("CAgQAA", page.Next);
    }

    [Fact]
    public async Task WithoutAQueryTheTrendingGifsAreAskedWithTheSameFilter()
    {
        var handler = new StubHandler(_ => Json("""{ "results": [], "next": "" }"""));

        var page = await Provider(handler, "k").SearchAsync(null, null, 10, Ct);

        var request = Assert.Single(handler.Requests);
        Assert.Equal("/v2/featured", request.AbsolutePath);
        Assert.Equal("high", QueryOf(request)["contentfilter"]);
        Assert.DoesNotContain("q", QueryOf(request).Keys);
        Assert.NotNull(page);
        Assert.Empty(page.Items);
        Assert.Null(page.Next);
    }

    [Fact]
    public async Task WithoutAKeyNothingIsAsked()
    {
        var handler = new StubHandler(_ => Json(_answer));

        Assert.Null(await Provider(handler, null).SearchAsync("кот", null, 10, Ct));
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.Found)]
    public async Task AFailedAnswerIsNoPage(HttpStatusCode status)
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(status));

        Assert.Null(await Provider(handler, "k").SearchAsync("кот", null, 10, Ct));
    }

    [Fact]
    public async Task ABrokenAnswerIsNoPage()
    {
        var handler = new StubHandler(_ => Json("{ not json"));

        Assert.Null(await Provider(handler, "k").SearchAsync("кот", null, 10, Ct));
    }

    [Theory]
    [InlineData("https://media.tenor.com/abc/cat.gif", true)]
    [InlineData("https://tenor.com/view/cat.gif", true)]
    [InlineData("http://media.tenor.com/abc/cat.gif", false)]
    [InlineData("https://media.tenor.com:8443/abc/cat.gif", false)]
    [InlineData("https://user@media.tenor.com/abc/cat.gif", false)]
    [InlineData("https://tenor.com.evil.test/cat.gif", false)]
    [InlineData("https://eviltenor.com/cat.gif", false)]
    [InlineData("https://169.254.169.254/latest", false)]
    public void OnlyTenorsMediaHostsOverHttpsAreMedia(string url, bool media) =>
        Assert.Equal(media, TenorGifProvider.IsTenorMedia(new Uri(url)));

    [Fact]
    public async Task ADownloadOffTheMediaHostIsNeverMade()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(FakeGifProvider.GifBytes) });

        Assert.Null(await Provider(handler, "k").DownloadAsync(new Uri("https://intranet.test/secret.gif"), 1024, Ct));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task ADownloadIsCappedAndReturnsTheBytes()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(FakeGifProvider.GifBytes) });
        var provider = Provider(handler, "k");
        var url = new Uri("https://media.tenor.com/abc/cat.gif");

        Assert.Equal(FakeGifProvider.GifBytes, await provider.DownloadAsync(url, 1024, Ct));
        Assert.Null(await provider.DownloadAsync(url, FakeGifProvider.GifBytes.Length - 1, Ct));
    }

    private static TenorGifProvider Provider(StubHandler handler, string? key) => new(
        new HttpClient(handler),
        new GifSettings(GifProviderKind.Tenor, key, 24, TimeSpan.FromSeconds(5), 1024 * 1024, 100),
        NullLogger<TenorGifProvider>.Instance);

    private static HttpResponseMessage Json(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static Dictionary<string, string> QueryOf(Uri url) => url.Query.TrimStart('?')
        .Split('&', StringSplitOptions.RemoveEmptyEntries)
        .Select(part => part.Split('=', 2))
        .ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]), StringComparer.Ordinal);

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            return Task.FromResult(answer(request));
        }
    }
}
