using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Platform.Http.Outbound;
using Platform.Modules.Media.LinkPreviews;

namespace Platform.Modules.Media.IntegrationTests.UrlImports;

/// <summary>
/// A local site on 127.0.0.1 that serves pictures and traps for the upload by link (E06-09): nothing leaves the
/// machine. Its <see cref="Resolver"/> gives test names their addresses; <see cref="Connector"/> lets a client reach
/// 127.0.0.1 only, every other address is judged by the real rule.
/// </summary>
public sealed class PictureSite : IAsyncDisposable
{
    /// <summary>The image limit the tests set; pictures around it test the cap.</summary>
    public const int ImageLimit = 4096;

    private readonly ConcurrentDictionary<string, int> _hits = new(StringComparer.Ordinal);
    private readonly WebApplication _site;

    private PictureSite(WebApplication site) => _site = site;

    public StubResolver Resolver { get; } = new();

    public int Port { get; private set; }

    /// <summary>The connector of the tests: loopback 127.0.0.1 is allowed, anything else must be public.</summary>
    public SafeConnector Connector => new(Resolver, a => a.Equals(IPAddress.Loopback) || PublicAddresses.IsPublic(a));

    /// <summary>The settings of the address rules with the site's port allowed.</summary>
    public LinkPreviewSettings Links => LinkPreviewSettings.Default with { AllowedPorts = new HashSet<int> { 80, 443, Port } };

    public static byte[] Png { get; } = SampleFiles.Png(1000);

    public bool WasHit(string path) => _hits.ContainsKey(path);

    public int Hits => _hits.Values.Sum();

    public Uri Url(string path, string host = "pictures.test") => new($"http://{host}:{Port}{path}");

    public static async Task<PictureSite> StartAsync(CancellationToken ct)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseKestrel(o => o.Listen(IPAddress.Loopback, 0));
        builder.Logging.ClearProviders();
        var site = new PictureSite(builder.Build());
        site.Map(site._site);
        await site._site.StartAsync(ct);
        site.Port = new Uri(site._site.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!
            .Addresses.Single()).Port;
        site.Resolver.Set("pictures.test", IPAddress.Loopback);
        site.Resolver.Set("metadata.test", IPAddress.Parse("169.254.169.254"));
        site.Resolver.Set("intranet.test", IPAddress.Parse("10.0.0.5"));
        return site;
    }

    public async ValueTask DisposeAsync() => await _site.DisposeAsync();

    private void Map(WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            _hits.AddOrUpdate(context.Request.Path, 1, (_, n) => n + 1);
            await next(context);
        });

        // The headers lie on purpose: only the bytes decide.
        app.MapGet("/pictures/cat.png", () => Results.Bytes(Png, "application/octet-stream"));
        app.MapGet("/pictures/cat.jpg", () => Results.Bytes(Png, "image/jpeg"));
        app.MapGet("/pictures/real.png", () => Results.Bytes(Pictures.Png(32, 24), "image/png"));
        app.MapGet("/pictures/fake.png", () => Results.Bytes(SampleFiles.Html(512), "image/png"));
        app.MapGet("/pictures/report.pdf", () => Results.Bytes(SampleFiles.Pdf(512), "image/png"));
        app.MapGet("/pictures/empty.png", () => Results.Bytes([], "image/png"));
        app.MapGet("/pictures/at-limit.png", () => Results.Bytes(SampleFiles.Png(ImageLimit), "image/png"));
        app.MapGet("/pictures/big.png", () => Results.Bytes(SampleFiles.Png(ImageLimit + 1), "image/png"));
        app.MapGet("/pictures/endless.png", async (HttpContext c) =>
        {
            // No length announced: the cap is counted while reading.
            c.Response.ContentType = "image/png";
            await c.Response.Body.WriteAsync(Png, c.RequestAborted);
            for (var i = 0; i < 64; i++)
            {
                await c.Response.Body.WriteAsync(new byte[1024], c.RequestAborted);
            }
        });
        app.MapGet("/pictures/bomb.png", async (HttpContext c) =>
        {
            // About 1 MB of zeros after a PNG header, sent as about 1 KB of gzip.
            c.Response.ContentType = "image/png";
            c.Response.Headers.ContentEncoding = "gzip";
            await using var gzip = new GZipStream(c.Response.Body, CompressionLevel.Fastest);
            await gzip.WriteAsync(Png, c.RequestAborted);
            await gzip.WriteAsync(new byte[1024 * 1024], c.RequestAborted);
        });
        app.MapGet("/pictures/missing.png", () => Results.NotFound());
        app.MapGet("/to-cat", () => Results.Redirect("/pictures/cat.png"));
        app.MapGet("/to-metadata", () => Results.Redirect($"http://metadata.test:{Port}/latest/meta-data/"));
        app.MapGet("/to-intranet", () => Results.Redirect($"http://intranet.test:{Port}/secret.png"));
        app.MapGet("/to-loopback", () => Results.Redirect($"http://127.0.0.1:{Port}/secret.png"));
        app.MapGet("/to-localhost-v6", () => Results.Redirect($"http://[::1]:{Port}/secret.png"));
        app.MapGet("/secret.png", () => Results.Bytes(Png, "image/png"));
    }

    /// <summary>DNS for tests: only the names it was given.</summary>
    public sealed class StubResolver : IDnsResolver
    {
        private readonly ConcurrentDictionary<string, IPAddress[]> _answers = new(StringComparer.OrdinalIgnoreCase);

        public void Set(string host, params IPAddress[] addresses) => _answers[host] = addresses;

        public Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct) =>
            _answers.TryGetValue(host, out var addresses)
                ? Task.FromResult(addresses)
                : throw new SocketException((int)SocketError.HostNotFound);
    }
}
