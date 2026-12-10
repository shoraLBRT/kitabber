using System.Globalization;
using System.Text.Json;

namespace Platform.Analytics;

/// <summary>
/// Reads the analytics database (ADR-0251): the statistics of authors take their numbers from it. A query names its
/// parameters as <c>{name:Type}</c>, and their values travel apart from its text, so nothing from a request becomes SQL.
/// </summary>
public interface IAnalyticsReader
{
    /// <summary><c>false</c> when no analytics database is read here: the numbers from it are unavailable.</summary>
    bool Enabled { get; }

    /// <summary>
    /// The rows of <paramref name="sql"/>, one JSON object each. A table no event has reached yet reads as empty.
    /// </summary>
    /// <exception cref="AnalyticsUnavailableException">The database did not answer or refused the query.</exception>
    Task<IReadOnlyList<JsonElement>> QueryAsync(
        string sql, IReadOnlyDictionary<string, string> parameters, CancellationToken cancellationToken);
}

/// <summary>The analytics database could not answer now; the caller shows its numbers as unavailable.</summary>
public sealed class AnalyticsUnavailableException : Exception
{
    public AnalyticsUnavailableException()
    {
    }

    public AnalyticsUnavailableException(string message)
        : base(message)
    {
    }

    public AnalyticsUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>No analytics database is read: <c>Analytics:Provider</c> is not ClickHouse, or no address is given.</summary>
public sealed class NoAnalyticsReader : IAnalyticsReader
{
    public bool Enabled => false;

    public Task<IReadOnlyList<JsonElement>> QueryAsync(
        string sql, IReadOnlyDictionary<string, string> parameters, CancellationToken cancellationToken) =>
        throw new AnalyticsUnavailableException("No analytics database is read here.");
}

/// <summary>
/// ClickHouse over its HTTP interface (ADR-0251). Every query is a GET, which ClickHouse runs as read-only whatever
/// the user may do, so the API cannot change the events even with the workers' user.
/// </summary>
public sealed class ClickHouseReader : IAnalyticsReader, IDisposable
{
    private const int _unknownTable = 60;

    private readonly ClickHouseOptions _options;
    private readonly HttpClient _http;

    public ClickHouseReader(ClickHouseOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _http = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(3),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        })
        {
            Timeout = TimeSpan.FromSeconds(10),
        };
    }

    public bool Enabled => true;

    public void Dispose() => _http.Dispose();

    public async Task<IReadOnlyList<JsonElement>> QueryAsync(
        string sql, IReadOnlyDictionary<string, string> parameters, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sql);
        ArgumentNullException.ThrowIfNull(parameters);
        var query = string.Concat(parameters.Select(p =>
            $"&param_{Uri.EscapeDataString(p.Key)}={Uri.EscapeDataString(p.Value)}"));
        var address = new Uri(
            _options.Url,
            $"?database={Uri.EscapeDataString(_options.Database)}"
            + $"&query={Uri.EscapeDataString(sql + "\nFORMAT JSONEachRow")}"
            + "&output_format_json_quote_64bit_integers=0"
            + query);
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.Add("X-ClickHouse-User", _options.User);
        request.Headers.Add("X-ClickHouse-Key", _options.Password);

        string text;
        try
        {
            using var response = await _http.SendAsync(request, cancellationToken);
            text = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var code = response.Headers.TryGetValues("X-ClickHouse-Exception-Code", out var codes)
                    && int.TryParse(codes.FirstOrDefault(), NumberStyles.None, CultureInfo.InvariantCulture, out var n)
                        ? n
                        : 0;
                if (code == _unknownTable)
                {
                    return [];
                }

                throw new AnalyticsUnavailableException(
                    $"ClickHouse answered {(int)response.StatusCode}: {(text.Length > 500 ? text[..500] : text)}");
            }
        }
        catch (HttpRequestException error)
        {
            throw new AnalyticsUnavailableException("ClickHouse did not answer.", error);
        }
        catch (TaskCanceledException error) when (!cancellationToken.IsCancellationRequested)
        {
            throw new AnalyticsUnavailableException("ClickHouse did not answer in time.", error);
        }

        var rows = new List<JsonElement>();
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            using var row = JsonDocument.Parse(line);
            rows.Add(row.RootElement.Clone());
        }

        return rows;
    }
}
