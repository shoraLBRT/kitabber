using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Platform.Telegram.Contracts;
using Platform.Telegram.Gateway.Files;

namespace Platform.Telegram.Gateway.BotApi;

/// <summary>
/// The files of messages through the Bot API (ADR-0003, Ф10; ADR-0240): <c>getFile</c> gives the path of a file up to
/// 20 MB, valid for an hour at least, and the file is read from <c>/file/bot&lt;token&gt;/&lt;path&gt;</c>. A download
/// goes on with a <c>Range</c> header; a server that ignores it gives the whole file, and the bytes already there are
/// skipped. A path that stopped working is asked for again once.
/// </summary>
internal sealed class BotApiFiles : ITelegramFiles, IDisposable
{
    /// <summary>The largest file the Bot API gives a bot.</summary>
    public const long BotApiLimit = 20 * 1024 * 1024;

    private static readonly TimeSpan _answerTimeout = TimeSpan.FromSeconds(30);

    private readonly BotApiOptions _options;
    private readonly HttpClient _http;

    public BotApiFiles(BotApiOptions options)
    {
        _options = options;
        _http = new HttpClient(new SocketsHttpHandler
        {
            // No trace of these requests: the addresses hold the token.
            ActivityHeadersPropagator = null,
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        })
        {
            Timeout = System.Threading.Timeout.InfiniteTimeSpan,
        };
    }

    public long MaxSize => BotApiLimit;

    public void Dispose() => _http.Dispose();

    public async Task<TelegramFileLocation> LocateAsync(string fileId, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_answerTimeout);
        HttpStatusCode status;
        string body;
        try
        {
            using var request = JsonContent.Create(new GetFile(fileId), options: BotApiJson.Options);
            using var response = await _http.PostAsync(_options.Method("getFile"), request, timeout.Token);
            status = response.StatusCode;
            body = await response.Content.ReadAsStringAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TelegramUnavailableException(TelegramUnavailableException.Timeout);
        }
        catch (HttpRequestException error)
        {
            throw new TelegramUnavailableException(TelegramUnavailableException.Network, inner: error);
        }

        Answer? answer;
        try
        {
            answer = JsonSerializer.Deserialize<Answer>(body, BotApiJson.Options);
        }
        catch (JsonException)
        {
            answer = null;
        }

        if (answer is { Ok: true, Result.FilePath: { Length: > 0 } path })
        {
            return new TelegramFileLocation(fileId, path, answer.Result.FileSize);
        }

        throw status switch
        {
            // "Bad Request: file is too big", or a file_id the bot does not know.
            HttpStatusCode.BadRequest when answer?.Description?.Contains("too big", StringComparison.OrdinalIgnoreCase) == true =>
                new TelegramFileRefusedException(TelegramFileFailure.TooLarge),
            HttpStatusCode.BadRequest => new TelegramFileRefusedException(TelegramFileFailure.Unavailable),
            HttpStatusCode.TooManyRequests => new TelegramUnavailableException(
                TelegramUnavailableException.RateLimited,
                answer?.Parameters?.RetryAfter is { } seconds and > 0 ? TimeSpan.FromSeconds(seconds) : null),
            HttpStatusCode.Unauthorized or HttpStatusCode.NotFound => new TelegramUnavailableException(TelegramUnavailableException.Unauthorized),
            HttpStatusCode.OK => new TelegramUnavailableException(TelegramUnavailableException.BadAnswer),
            _ => new TelegramUnavailableException(TelegramUnavailableException.Refused),
        };
    }

    public async Task<Stream> OpenAsync(TelegramFileLocation file, long offset, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(file);
        var response = await GetAsync(file.Path, offset, ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            response.Dispose();
            response = await GetAsync((await LocateAsync(file.FileId, ct)).Path, offset, ct);
        }

        if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
        {
            response.Dispose();
            return Stream.Null;
        }

        if (!response.IsSuccessStatusCode)
        {
            var status = response.StatusCode;
            response.Dispose();
            throw new HttpRequestException($"Telegram did not give the file: {(int)status}", null, status);
        }

        var stream = new ResponseStream(response, await response.Content.ReadAsStreamAsync(ct));
        if (offset > 0 && response.StatusCode != HttpStatusCode.PartialContent)
        {
            await SkipAsync(stream, offset, ct);
        }

        return stream;
    }

    private async Task<HttpResponseMessage> GetAsync(string path, long offset, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, _options.File(path));
        if (offset > 0)
        {
            request.Headers.Range = new RangeHeaderValue(offset, null);
        }

        try
        {
            return await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        }
        catch (HttpRequestException error)
        {
            throw new TelegramUnavailableException(TelegramUnavailableException.Network, inner: error);
        }
    }

    private static async Task SkipAsync(Stream stream, long count, CancellationToken ct)
    {
        var buffer = new byte[81920];
        while (count > 0)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, count)), ct);
            if (read == 0)
            {
                throw new IOException("The file is shorter than the bytes already downloaded.");
            }

            count -= read;
        }
    }

    private sealed record GetFile(string FileId);

    private sealed record Answer(bool Ok, ApiFilePath? Result, string? Description, AnswerParameters? Parameters);

    private sealed record ApiFilePath(string? FilePath, long? FileSize);

    private sealed record AnswerParameters(int? RetryAfter);

    // The body of the answer that disposes the answer with it.
    private sealed class ResponseStream(HttpResponseMessage response, Stream inner) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            inner.ReadAsync(buffer, cancellationToken);

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            inner.ReadAsync(buffer, offset, count, cancellationToken);

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
                response.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
