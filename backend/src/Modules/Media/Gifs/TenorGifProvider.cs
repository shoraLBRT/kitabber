using System.Net;
using System.Net.Http;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Platform.Modules.Media.LinkPreviews;

namespace Platform.Modules.Media.Gifs;

/// <summary>
/// The GIF catalogue of Tenor, API v2 (E06-11, ADR-0162). Every search goes with <c>contentfilter=high</c> — Tenor's
/// strictest filter, G-rated content only — and the key from <c>Media:Gifs:ApiKey</c>, only to the fixed API host
/// <see cref="ApiHost"/>; media are downloaded only from Tenor's media hosts over HTTPS. The client's handler is the one
/// of <see cref="SafeHttp"/>: connections only to public addresses, no redirects, no cookies; bodies are read up to a cap.
/// </summary>
public sealed partial class TenorGifProvider(HttpClient http, GifSettings settings, ILogger<TenorGifProvider> logger)
    : IGifProvider
{
    /// <summary>The name of the client in <c>IHttpClientFactory</c>.</summary>
    public const string ClientName = "media.gifs";

    /// <summary>The one host the searches go to.</summary>
    public const string ApiHost = "tenor.googleapis.com";

    /// <summary>The strictest content filter of Tenor: always sent, never configurable.</summary>
    public const string ContentFilter = "high";

    private const int _maxAnswerBytes = 2 * 1024 * 1024;
    private const int _maxCursorLength = 128;

    public async Task<GifPage?> SearchAsync(string? query, string? cursor, int limit, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(settings.ApiKey))
        {
            return null;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(settings.Timeout);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, SearchUrl(query, cursor, limit, settings.ApiKey))
            {
                // HTTP/1.1 or 2 only: HTTP/3 goes over QUIC, which does not pass through the safe connector.
                Version = HttpVersion.Version11,
                VersionPolicy = HttpVersionPolicy.RequestVersionOrLower,
            };
            request.Headers.Accept.ParseAdd("application/json");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                LogFailed(logger, (int)response.StatusCode);
                return null;
            }

            var (bytes, complete) = await SafeHttp.ReadAsync(response.Content, _maxAnswerBytes, stopAtHeadEnd: false, timeout.Token);
            return complete ? Parse(bytes) : null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            LogFailed(logger, 0);
            return null;
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or JsonException)
        {
            LogFailed(logger, 0);
            return null;
        }
    }

    public bool IsMediaUrl(Uri url) => IsTenorMedia(url);

    public async Task<byte[]?> DownloadAsync(Uri url, int cap, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (!IsTenorMedia(url))
        {
            return null;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(settings.Timeout);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url)
            {
                Version = HttpVersion.Version11,
                VersionPolicy = HttpVersionPolicy.RequestVersionOrLower,
            };
            request.Headers.Accept.ParseAdd("image/gif,image/webp,image/*;q=0.8");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var (bytes, complete) = await SafeHttp.ReadAsync(response.Content, cap, stopAtHeadEnd: false, timeout.Token);
            return complete ? bytes : null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException)
        {
            return null;
        }
    }

    /// <summary>The address of a search (<c>/v2/search</c>) or, without a query, of the trending GIFs (<c>/v2/featured</c>).</summary>
    public static Uri SearchUrl(string? query, string? cursor, int limit, string key)
    {
        var parameters = new List<KeyValuePair<string, string>>();
        if (!string.IsNullOrWhiteSpace(query))
        {
            parameters.Add(new("q", query.Trim()));
        }

        parameters.Add(new("key", key));
        parameters.Add(new("client_key", "platform"));
        parameters.Add(new("contentfilter", ContentFilter));
        parameters.Add(new("media_filter", "gif,tinygif"));
        parameters.Add(new("locale", "ru_RU"));
        parameters.Add(new("country", "RU"));
        parameters.Add(new("limit", limit.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        if (!string.IsNullOrEmpty(cursor))
        {
            parameters.Add(new("pos", cursor));
        }

        var path = string.IsNullOrWhiteSpace(query) ? "featured" : "search";
        var queryString = string.Join('&', parameters.Select(p => $"{p.Key}={Uri.EscapeDataString(p.Value)}"));
        return new Uri($"https://{ApiHost}/v2/{path}?{queryString}");
    }

    /// <summary>
    /// The GIFs of an answer of Tenor: each with a <c>gif</c> and a <c>tinygif</c> on its media host, the rest is
    /// skipped; <c>next</c> becomes the cursor unless it is empty.
    /// </summary>
    public static GifPage Parse(ReadOnlySpan<byte> json)
    {
        var reader = new Utf8JsonReader(json);
        using var document = JsonDocument.ParseValue(ref reader);
        var root = document.RootElement;
        var items = new List<GifItem>();
        if (root.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array)
        {
            foreach (var result in results.EnumerateArray())
            {
                if (ItemOf(result) is { } item)
                {
                    items.Add(item);
                }
            }
        }

        var next = root.TryGetProperty("next", out var pos) && pos.ValueKind == JsonValueKind.String ? pos.GetString() : null;
        return new GifPage(items, next is { Length: > 0 and <= _maxCursorLength } && next != "0" ? next : null);
    }

    /// <summary>Tenor's media are served over HTTPS from <c>tenor.com</c> and its subdomains (<c>media.tenor.com</c>).</summary>
    public static bool IsTenorMedia(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        return url.IsAbsoluteUri && url.Scheme == Uri.UriSchemeHttps && url.IsDefaultPort && string.IsNullOrEmpty(url.UserInfo)
            && (url.IdnHost.Equals("tenor.com", StringComparison.OrdinalIgnoreCase)
                || url.IdnHost.EndsWith(".tenor.com", StringComparison.OrdinalIgnoreCase));
    }

    private static GifItem? ItemOf(JsonElement result)
    {
        if (result.ValueKind != JsonValueKind.Object
            || !result.TryGetProperty("id", out var idElement) || idElement.ValueKind != JsonValueKind.String
            || !result.TryGetProperty("media_formats", out var formats) || formats.ValueKind != JsonValueKind.Object
            || FormatOf(formats, "gif") is not { } original || FormatOf(formats, "tinygif") is not { } preview)
        {
            return null;
        }

        var id = idElement.GetString();
        if (!GifItem.IsValidId(id))
        {
            return null;
        }

        var title = TextOf(result, "content_description") is { Length: > 0 } description ? description : TextOf(result, "title");
        return new GifItem(id!, GifItem.TitleOf(title), preview.Url, original.Url, original.Width, original.Height);
    }

    private static (Uri Url, int Width, int Height)? FormatOf(JsonElement formats, string name)
    {
        if (!formats.TryGetProperty(name, out var format) || format.ValueKind != JsonValueKind.Object
            || TextOf(format, "url") is not { } address
            || !Uri.TryCreate(address, UriKind.Absolute, out var url) || !IsTenorMedia(url))
        {
            return null;
        }

        var width = 1;
        var height = 1;
        if (format.TryGetProperty("dims", out var dims) && dims.ValueKind == JsonValueKind.Array && dims.GetArrayLength() == 2
            && dims[0].TryGetInt32(out var w) && dims[1].TryGetInt32(out var h) && w > 0 && h > 0)
        {
            width = w;
            height = h;
        }

        return (url, width, height);
    }

    private static string? TextOf(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    [LoggerMessage(Level = LogLevel.Warning, Message = "The GIF provider did not answer the search (status {Status}).")]
    private static partial void LogFailed(ILogger logger, int status);
}
