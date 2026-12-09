using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Platform.Telegram.IntegrationTests;

/// <summary>
/// A local HTTP server for the files: <c>getFile</c> and the download as the Bot API documents them, the download
/// honouring a <c>Range</c> header unless told not to, and the storage's signed address taking a <c>PUT</c>. A test can
/// cut a download after some bytes, or make the storage refuse the address.
/// </summary>
internal sealed class FakeFileServer : IAsyncDisposable
{
    /// <summary>A file id whose <c>getFile</c> Telegram answers with "file is too big".</summary>
    public const string TooBig = "too-big";

    private readonly WebApplication _app;
    private readonly ConcurrentDictionary<string, (byte[] Content, bool TellSize)> _files = new();
    private readonly ConcurrentQueue<long> _cuts = new();
    private readonly ConcurrentQueue<string?> _ranges = new();
    private readonly ConcurrentDictionary<string, byte[]> _uploads = new();

    private FakeFileServer()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        _app = builder.Build();
        _app.MapPost($"/bot{FakeTelegramServer.Token}/getFile", (RequestDelegate)GetFileAsync);
        _app.MapGet($"/file/bot{FakeTelegramServer.Token}/files/{{id}}", (RequestDelegate)DownloadAsync);
        _app.MapPut("/upload/{name}", (RequestDelegate)UploadAsync);
    }

    public Uri Url => new(_app.Urls.First());

    /// <summary>Whether the download ignores <c>Range</c> and always gives the whole file.</summary>
    public bool IgnoreRange { get; set; }

    /// <summary>Whether the storage answers a <c>PUT</c> with 403, as to an expired address.</summary>
    public bool RefuseUploads { get; set; }

    /// <summary>The <c>Range</c> headers of the downloads, <c>null</c> for none.</summary>
    public IReadOnlyList<string?> Ranges => [.. _ranges];

    public static async Task<FakeFileServer> StartAsync()
    {
        var server = new FakeFileServer();
        await server._app.StartAsync(TestContext.Current.CancellationToken);
        return server;
    }

    /// <summary>Adds a file; <paramref name="tellSize"/> <c>false</c> leaves <c>file_size</c> out of <c>getFile</c>.</summary>
    public void Add(string fileId, byte[] content, bool tellSize = true) => _files[fileId] = (content, tellSize);

    /// <summary>The next download breaks after <paramref name="bytes"/> bytes.</summary>
    public void CutAfter(long bytes) => _cuts.Enqueue(bytes);

    /// <summary>The address the storage takes a file at.</summary>
    public Uri UploadUrl(string name) => new(Url, $"/upload/{name}");

    /// <summary>What was put at <see cref="UploadUrl"/>.</summary>
    public byte[]? Uploaded(string name) => _uploads.TryGetValue(name, out var bytes) ? bytes : null;

    public ValueTask DisposeAsync() => _app.DisposeAsync();

    private async Task GetFileAsync(HttpContext context)
    {
        var request = (await JsonSerializer.DeserializeAsync<JsonObject>(context.Request.Body))!;
        var id = request["file_id"]!.GetValue<string>();
        if (id == TooBig || !_files.TryGetValue(id, out var file))
        {
            context.Response.StatusCode = 400;
            await context.Response.WriteAsJsonAsync(new
            {
                ok = false,
                error_code = 400,
                description = id == TooBig ? "Bad Request: file is too big" : "Bad Request: invalid file_id",
            });
            return;
        }

        await context.Response.WriteAsJsonAsync(new
        {
            ok = true,
            result = new
            {
                file_id = id,
                file_unique_id = "u-" + id,
                file_size = file.TellSize ? file.Content.LongLength : (long?)null,
                file_path = "files/" + id,
            },
        });
    }

    private async Task DownloadAsync(HttpContext context)
    {
        var id = (string)context.Request.RouteValues["id"]!;
        if (!_files.TryGetValue(id, out var file))
        {
            context.Response.StatusCode = 404;
            return;
        }

        var range = context.Request.Headers.Range.ToString();
        _ranges.Enqueue(range.Length == 0 ? null : range);
        var offset = 0L;
        if (!IgnoreRange && range.StartsWith("bytes=", StringComparison.Ordinal))
        {
            offset = long.Parse(range["bytes=".Length..].TrimEnd('-'), System.Globalization.CultureInfo.InvariantCulture);
            context.Response.StatusCode = 206;
            context.Response.Headers.ContentRange = $"bytes {offset}-{file.Content.Length - 1}/{file.Content.Length}";
        }

        var body = file.Content.AsMemory((int)offset);
        context.Response.ContentLength = body.Length;
        if (_cuts.TryDequeue(out var cut))
        {
            await context.Response.Body.WriteAsync(body[..(int)Math.Min(cut, body.Length)]);
            await context.Response.Body.FlushAsync();
            // Time for the bytes to leave before the line is cut.
            await Task.Delay(200);
            context.Abort();
            return;
        }

        await context.Response.Body.WriteAsync(body);
    }

    private async Task UploadAsync(HttpContext context)
    {
        if (RefuseUploads)
        {
            context.Response.StatusCode = 403;
            return;
        }

        using var buffer = new MemoryStream();
        await context.Request.Body.CopyToAsync(buffer);
        _uploads[(string)context.Request.RouteValues["name"]!] = buffer.ToArray();
    }
}
