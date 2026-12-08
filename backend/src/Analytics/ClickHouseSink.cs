using System.Collections.Concurrent;
using System.Globalization;
using System.Text;

namespace Platform.Analytics;

/// <summary>Where ClickHouse is and who writes to it.</summary>
public sealed record ClickHouseOptions(Uri Url, string Database, string User, string Password)
{
    // The password stays out of logs: a record would print it.
    public override string ToString() => $"{Url} {Database} {User}";
}

/// <summary>
/// ClickHouse over its HTTP interface (ADR-0234): an insert is one POST of JSON lines, so no client library is needed.
/// The stream's schema is applied before its first insert, not at the start of the host. Every insert carries its
/// token as <c>insert_deduplication_token</c>: the table remembers the latest ones
/// (<c>non_replicated_deduplication_window</c>) and ignores a repeat.
/// </summary>
public sealed class ClickHouseSink : IAnalyticsSink, IDisposable
{
    private const int _unknownTable = 60;

    // The codes of ClickHouse for rows it cannot read or that do not fit the columns: CANNOT_PARSE_* (6, 26, 27, 38, 41,
    // 72, 376, 441), TYPE_MISMATCH (53), ARGUMENT_OUT_OF_BOUND (69), INCORRECT_DATA (117), CANNOT_INSERT_NULL (349),
    // UNKNOWN_ELEMENT_OF_ENUM (691). Everything else — access, memory, too many parts, a full disk — may pass.
    private static readonly HashSet<int> _badRows = [6, 26, 27, 38, 41, 53, 69, 72, 117, 349, 376, 441, 691];

    private readonly ConcurrentDictionary<string, bool> _ready = new(StringComparer.Ordinal);
    private readonly ClickHouseOptions _options;
    private readonly HttpClient _http;

    public ClickHouseSink(ClickHouseOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _http = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(5),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        })
        {
            Timeout = TimeSpan.FromSeconds(30),
        };
    }

    public void Dispose() => _http.Dispose();

    public async Task InsertAsync(
        AnalyticsStreamDefinition stream, string token, IReadOnlyList<string> rows, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(rows);
        if (!_ready.ContainsKey(stream.Name))
        {
            foreach (var statement in stream.Schema)
            {
                await SendAsync([], statement, cancellationToken);
            }

            _ready[stream.Name] = true;
        }

        try
        {
            await SendAsync(
                [
                    ("query", $"INSERT INTO {stream.Table} FORMAT JSONEachRow"),
                    ("insert_deduplicate", "1"),
                    ("insert_deduplication_token", token),
                    ("async_insert", "0"),
                    ("date_time_input_format", "best_effort"),
                    // A newer host may append a column that older workers, still running, did not create.
                    ("input_format_skip_unknown_fields", "1"),
                ],
                string.Join('\n', rows),
                cancellationToken);
        }
        catch (ClickHouseException error) when (error.Code == _unknownTable)
        {
            // Somebody dropped the table, or the database was made anew: the retry creates it again.
            _ready.TryRemove(stream.Name, out _);
            throw;
        }
        catch (ClickHouseException error) when (_badRows.Contains(error.Code))
        {
            throw new AnalyticsRejectedException(error.Message, error);
        }
    }

    private async Task SendAsync(
        (string Name, string Value)[] parameters, string body, CancellationToken cancellationToken)
    {
        var query = string.Concat(parameters.Select(p => $"&{p.Name}={Uri.EscapeDataString(p.Value)}"));
        var address = new Uri(_options.Url, $"?database={Uri.EscapeDataString(_options.Database)}{query}");
        using var request = new HttpRequestMessage(HttpMethod.Post, address)
        {
            Content = new StringContent(body, Encoding.UTF8),
        };
        request.Headers.Add("X-ClickHouse-User", _options.User);
        request.Headers.Add("X-ClickHouse-Key", _options.Password);
        using var response = await _http.SendAsync(request, cancellationToken);
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var code = response.Headers.TryGetValues("X-ClickHouse-Exception-Code", out var codes)
            && int.TryParse(codes.FirstOrDefault(), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
                ? number
                : 0;
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        throw new ClickHouseException(
            code, $"ClickHouse answered {(int)response.StatusCode}: {(text.Length > 500 ? text[..500] : text)}");
    }

    private sealed class ClickHouseException(int code, string message) : Exception(message)
    {
        public int Code => code;
    }
}
