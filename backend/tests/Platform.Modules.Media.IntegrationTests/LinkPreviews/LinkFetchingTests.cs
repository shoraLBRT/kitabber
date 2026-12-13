using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Http.Outbound;
using Platform.Modules.Media.LinkPreviews;

namespace Platform.Modules.Media.IntegrationTests.LinkPreviews;

/// <summary>
/// E06-10 (ADR-0138): the HTTP fetcher with its real handler against a local site on loopback. The test resolver gives
/// names their addresses and the tests let the connector reach 127.0.0.1 only, so nothing leaves the machine; a link,
/// a redirect or a DNS answer that points inside is refused before any connection, the timeout and the byte cap hold
/// (after decompression too), and only the allow-listed oEmbed endpoints are ever asked.
/// </summary>
public sealed class LinkFetchingTests : IAsyncLifetime
{
    private readonly ConcurrentDictionary<string, int> _hits = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<string> _hosts = new();
    private readonly StubResolver _resolver = new();
    private WebApplication _site = null!;
    private int _port;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseKestrel(o => o.Listen(IPAddress.Loopback, 0));
        builder.Logging.ClearProviders();
        _site = builder.Build();
        _site.Use(async (context, next) =>
        {
            _hits.AddOrUpdate(context.Request.Path, 1, (_, n) => n + 1);
            _hosts.Enqueue(context.Request.Host.Host);
            await next(context);
        });
        _site.MapGet("/page", () => Results.Content(
            "<html><head><meta property=\"og:title\" content=\"Local page\"><meta property=\"og:image\" content=\"/c.png\">" +
            "</head><body>body</body></html>", "text/html; charset=utf-8"));
        _site.MapGet("/to-metadata", (HttpContext c) => Results.Redirect($"http://metadata.test:{_port}/latest/meta-data/"));
        _site.MapGet("/to-loopback", (HttpContext c) => Results.Redirect($"http://127.0.0.1:{_port}/secret"));
        _site.MapGet("/to-mapped", (HttpContext c) => Results.Redirect($"http://[::ffff:127.0.0.1]:{_port}/secret"));
        _site.MapGet("/to-file", () => Results.Redirect("file:///etc/passwd"));
        _site.MapGet("/to-page", () => Results.Redirect("/page", permanent: true));
        _site.MapGet("/loop", () => Results.Redirect("/loop"));
        _site.MapGet("/secret", () => Results.Content("<title>secret</title>", "text/html"));
        _site.MapGet("/picture", () => Results.Bytes([0x89, 0x50, 0x4E, 0x47], "image/png"));
        _site.MapGet("/slow", async (HttpContext c) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30), c.RequestAborted);
            return Results.Content("<title>late</title>", "text/html");
        });
        _site.MapGet("/bomb", async (HttpContext c) =>
        {
            // 32 MB of spaces before the title, sent as about 32 KB of gzip.
            c.Response.ContentType = "text/html";
            c.Response.Headers.ContentEncoding = "gzip";
            await using var gzip = new GZipStream(c.Response.Body, CompressionLevel.Fastest);
            await gzip.WriteAsync("<html><head>"u8.ToArray(), c.RequestAborted);
            var spaces = new byte[64 * 1024];
            Array.Fill(spaces, (byte)' ');
            for (var i = 0; i < 512; i++)
            {
                await gzip.WriteAsync(spaces, c.RequestAborted);
            }

            await gzip.WriteAsync("<title>after the bomb</title></head>"u8.ToArray(), c.RequestAborted);
        });
        await _site.StartAsync(Ct);
        _port = new Uri(_site.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()).Port;
        _resolver.Set("site.test", IPAddress.Loopback);
    }

    public async ValueTask DisposeAsync() => await _site.DisposeAsync();

    [Fact]
    public async Task APageIsReadOverTheAddressThatWasCheckedAndResolvedOnce()
    {
        var fetch = await Fetcher().FetchAsync(Local("site.test", "/page"), Ct);

        Assert.Null(fetch.Failure);
        Assert.Equal("Local page", fetch.Preview!.Title);
        Assert.Equal($"http://site.test:{_port}/c.png", fetch.Preview.ImageUrl);
        // The request carried the name, the socket went to the one answer the check saw.
        Assert.Equal("site.test", Assert.Single(_hosts));
        Assert.Equal(1, _resolver.Asked("site.test"));
    }

    [Fact]
    public async Task ARedirectIsFollowedAndTheFinalAddressIsKept()
    {
        var fetch = await Fetcher().FetchAsync(Local("site.test", "/to-page"), Ct);

        Assert.Equal($"http://site.test:{_port}/page", fetch.Preview!.Url);
    }

    [Fact]
    public async Task ARedirectToCloudMetadataIsBlockedBeforeAnyConnection()
    {
        _resolver.Set("metadata.test", IPAddress.Parse("169.254.169.254"));

        var fetch = await Fetcher().FetchAsync(Local("site.test", "/to-metadata"), Ct);

        Assert.Equal(LinkPreviewFailure.Blocked, fetch.Failure);
        Assert.Equal(1, _resolver.Asked("metadata.test"));
    }

    [Theory]
    [InlineData("/to-loopback")]
    [InlineData("/to-mapped")]
    [InlineData("/to-file")]
    public async Task ARedirectToAnInternalLiteralOrAnotherSchemeIsBlocked(string path)
    {
        var fetch = await Fetcher().FetchAsync(Local("site.test", path), Ct);

        Assert.Equal(LinkPreviewFailure.Blocked, fetch.Failure);
        Assert.False(_hits.ContainsKey("/secret"));
    }

    [Fact]
    public async Task ARedirectLoopStopsAfterTheLimit()
    {
        var fetch = await Fetcher().FetchAsync(Local("site.test", "/loop"), Ct);

        Assert.Equal(LinkPreviewFailure.Failed, fetch.Failure);
        Assert.Equal(SafeHttp.MaxRedirects + 1, _hits["/loop"]);
    }

    [Fact]
    public async Task AHostWithAnyAddressInsideIsBlockedWhateverElseItResolvesTo()
    {
        // The real rule, no loopback allowed: one private answer among public ones is enough to refuse.
        _resolver.Set("rebind.test", IPAddress.Parse("93.184.216.34"), IPAddress.Parse("10.0.0.1"));
        _resolver.Set("local.test", IPAddress.Loopback);
        _resolver.Set("v6.test", IPAddress.Parse("::ffff:192.168.0.1"));
        var fetcher = Fetcher(connector: new SafeConnector(_resolver));

        foreach (var host in (string[])["rebind.test", "local.test", "v6.test"])
        {
            var fetch = await fetcher.FetchAsync(Local(host, "/page"), Ct);
            Assert.Equal(LinkPreviewFailure.Blocked, fetch.Failure);
        }

        Assert.Empty(_hits);
    }

    [Fact]
    public async Task ALinkToAnInternalLiteralIsBlockedWithoutResolvingOrConnecting()
    {
        var fetch = await Fetcher(connector: new SafeConnector(_resolver)).FetchAsync(new Uri($"http://127.0.0.1:{_port}/secret"), Ct);

        Assert.Equal(LinkPreviewFailure.Blocked, fetch.Failure);
        Assert.Empty(_hits);
    }

    [Fact]
    public async Task ASlowSiteRunsIntoTheTimeout()
    {
        var watch = Stopwatch.StartNew();

        var fetch = await Fetcher(timeout: TimeSpan.FromMilliseconds(300)).FetchAsync(Local("site.test", "/slow"), Ct);

        Assert.Equal(LinkPreviewFailure.TimedOut, fetch.Failure);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), watch.Elapsed.ToString());
    }

    [Fact]
    public async Task ACompressedBombIsCutAtTheCapAfterDecompression()
    {
        var fetch = await Fetcher(maxBytes: 64 * 1024).FetchAsync(Local("site.test", "/bomb"), Ct);

        // The title lies 32 MB in: the reading stopped long before it.
        Assert.Null(fetch.Failure);
        Assert.Null(fetch.Preview!.Title);
    }

    [Fact]
    public async Task AnAnswerThatIsNotAPageHasNoPreview()
    {
        var fetch = await Fetcher().FetchAsync(Local("site.test", "/picture"), Ct);

        Assert.Equal(LinkPreviewFailure.UnsupportedType, fetch.Failure);
    }

    [Fact]
    public async Task AnEndlessPageIsReadOnlyUpToTheCap()
    {
        var body = new EndlessStream("<html><head><title>Endless</title>"u8.ToArray());
        using var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = Html(new StreamContent(body)),
        });

        var fetch = await Fetcher(handler, maxBytes: 100_000).FetchAsync(new Uri("https://example.org/endless"), Ct);

        Assert.Equal("Endless", fetch.Preview!.Title);
        Assert.InRange(body.Served, 100_000, 100_001);
    }

    [Fact]
    public async Task ThePageIsReadOnlyUpToTheEndOfItsHead()
    {
        var body = new EndlessStream("<html><head><title>Short</title></head><body>"u8.ToArray());
        using var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = Html(new StreamContent(body)),
        });

        var fetch = await Fetcher(handler).FetchAsync(new Uri("https://example.org/long"), Ct);

        Assert.Equal("Short", fetch.Preview!.Title);
        Assert.True(body.Served < 64 * 1024, body.Served.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task AnAllowListedProviderIsAskedThroughOEmbedAndItsHtmlIsDropped()
    {
        var asked = new ConcurrentQueue<Uri>();
        using var handler = new StubHandler(request =>
        {
            asked.Enqueue(request.RequestUri!);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"title":"Clip","author_name":"Someone","html":"<script>alert(1)</script>"}""",
                    Encoding.UTF8, "application/json"),
            };
        });

        var fetch = await Fetcher(handler).FetchAsync(new Uri("https://youtu.be/dQw4w9WgXcQ"), Ct);

        Assert.Equal(("Clip", "Someone", "youtube"), (fetch.Preview!.Title, fetch.Preview.AuthorName, fetch.Preview.Provider));
        Assert.Equal("https://www.youtube-nocookie.com/embed/dQw4w9WgXcQ", fetch.Preview.EmbedUrl);
        Assert.Equal("www.youtube.com", Assert.Single(asked).Host);
    }

    [Fact]
    public async Task AnOEmbedEndpointNamedByAPageIsNeverAsked()
    {
        var asked = new ConcurrentQueue<Uri>();
        using var handler = new StubHandler(request =>
        {
            asked.Enqueue(request.RequestUri!);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = Html(new StringContent(
                    "<head><title>Page</title><link rel=\"alternate\" type=\"application/json+oembed\" " +
                    "href=\"https://oembed.example/endpoint?url=x\"></head>")),
            };
        });

        var fetch = await Fetcher(handler).FetchAsync(new Uri("https://example.org/post"), Ct);

        Assert.Equal(("Page", null), (fetch.Preview!.Title, fetch.Preview.Provider));
        Assert.Equal("example.org", Assert.Single(asked).Host);
    }

    [Fact]
    public async Task AnOEmbedAnswerOverItsCapFallsBackToThePage()
    {
        using var handler = new StubHandler(request => request.RequestUri!.AbsolutePath == "/oembed"
            ? new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "{\"title\":\"" + new string('a', HttpLinkPreviewFetcher.MaxOEmbedBytes) + "\"}", Encoding.UTF8, "application/json"),
            }
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = Html(new StringContent("<title>From the page</title>")) });

        var fetch = await Fetcher(handler).FetchAsync(new Uri("https://www.youtube.com/watch?v=dQw4w9WgXcQ"), Ct);

        Assert.Equal(("From the page", "youtube"), (fetch.Preview!.Title, fetch.Preview.Provider));
    }

    private Uri Local(string host, string path) => new($"http://{host}:{_port}{path}");

    private HttpLinkPreviewFetcher Fetcher(
        HttpMessageHandler? handler = null, SafeConnector? connector = null, TimeSpan? timeout = null, int maxBytes = 1024 * 1024)
    {
        var settings = new LinkPreviewSettings(timeout ?? TimeSpan.FromSeconds(5), maxBytes, new HashSet<int> { 80, 443, _port });

        // Only the local site is reachable: loopback is allowed here, and only 127.0.0.1.
        connector ??= new SafeConnector(_resolver, address => address.Equals(IPAddress.Loopback));
        var client = new HttpClient(handler ?? SafeHttp.CreateHandler(connector), disposeHandler: handler is null);
        return new HttpLinkPreviewFetcher(client, settings, NullLogger<HttpLinkPreviewFetcher>.Instance);
    }

    private static HttpContent Html(HttpContent content)
    {
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/html");
        return content;
    }

    private sealed class StubResolver : IDnsResolver
    {
        private readonly ConcurrentDictionary<string, IPAddress[]> _answers = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, int> _asked = new(StringComparer.OrdinalIgnoreCase);

        public void Set(string host, params IPAddress[] addresses) => _answers[host] = addresses;

        public int Asked(string host) => _asked.GetValueOrDefault(host);

        public Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct)
        {
            _asked.AddOrUpdate(host, 1, (_, n) => n + 1);
            return _answers.TryGetValue(host, out var addresses)
                ? Task.FromResult(addresses)
                : throw new SocketException((int)SocketError.HostNotFound);
        }
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(answer(request));
    }

    /// <summary>A body that never ends: its start, then spaces for ever; it counts what was read.</summary>
    private sealed class EndlessStream(byte[] start) : Stream
    {
        public long Served { get; private set; }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => Served; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            for (var i = 0; i < count; i++)
            {
                buffer[offset + i] = Served + i < start.Length ? start[Served + i] : (byte)' ';
            }

            Served += count;
            return count;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
