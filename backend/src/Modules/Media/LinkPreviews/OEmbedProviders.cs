using System.Text.RegularExpressions;
using System.Web;

namespace Platform.Modules.Media.LinkPreviews;

/// <summary>
/// A provider of the oEmbed allow list (ADR-0138): its fixed endpoint, and the player the server builds itself.
/// </summary>
/// <param name="Name">The provider's code in <see cref="LinkPreview.Provider"/>.</param>
/// <param name="Endpoint">The oEmbed endpoint; the link goes into its <c>url</c> parameter.</param>
/// <param name="EmbedUrl">The player for the link, or null when the provider's content is shown as a card.</param>
public sealed record OEmbedMatch(string Name, Uri Endpoint, string? EmbedUrl);

/// <summary>
/// The oEmbed providers the server asks (ADR-0138). The list is fixed in code: an endpoint is never taken from a page's
/// <c>&lt;link rel="alternate" type="application/json+oembed"&gt;</c>, and the <c>html</c> of an answer is never kept.
/// Telegram has no oEmbed endpoint; its posts are read by their Open Graph tags like any page.
/// </summary>
public static partial class OEmbedProviders
{
    /// <summary>The provider of <paramref name="url"/>, or null when it is not on the list.</summary>
    public static OEmbedMatch? Match(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (url.Scheme != Uri.UriSchemeHttps && url.Scheme != Uri.UriSchemeHttp)
        {
            return null;
        }

        var host = url.IdnHost.ToLowerInvariant();
        foreach (var prefix in (string[])["www.", "m.", "mobile."])
        {
            if (host.StartsWith(prefix, StringComparison.Ordinal))
            {
                host = host[prefix.Length..];
                break;
            }
        }

        var segments = url.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        switch (host)
        {
            case "youtube.com" or "youtu.be":
                return YouTubeId(host, segments, url) is { } video
                    ? new OEmbedMatch("youtube", Endpoint("https://www.youtube.com/oembed?format=json", url),
                        $"https://www.youtube-nocookie.com/embed/{video}")
                    : null;
            case "vimeo.com":
                return segments is [var id] && VimeoId().IsMatch(id)
                    ? new OEmbedMatch("vimeo", Endpoint("https://vimeo.com/api/oembed.json?dnt=true", url),
                        $"https://player.vimeo.com/video/{id}?dnt=1")
                    : null;
            case "x.com" or "twitter.com":
                return segments is [_, "status", var post, ..] && Digits().IsMatch(post)
                    ? new OEmbedMatch("x", Endpoint("https://publish.twitter.com/oembed?omit_script=1&dnt=true", url), null)
                    : null;
            default:
                return null;
        }
    }

    private static string? YouTubeId(string host, string[] segments, Uri url)
    {
        var id = host == "youtu.be"
            ? segments.FirstOrDefault()
            : segments switch
            {
                ["watch"] => HttpUtility.ParseQueryString(url.Query)["v"],
                ["shorts" or "embed" or "live", var value, ..] => value,
                _ => null,
            };
        return id is not null && YouTubeVideoId().IsMatch(id) ? id : null;
    }

    private static Uri Endpoint(string endpoint, Uri url) => new($"{endpoint}&url={Uri.EscapeDataString(url.AbsoluteUri)}");

    [GeneratedRegex("^[A-Za-z0-9_-]{11}$")]
    private static partial Regex YouTubeVideoId();

    [GeneratedRegex("^[0-9]{1,12}$")]
    private static partial Regex VimeoId();

    [GeneratedRegex("^[0-9]{1,25}$")]
    private static partial Regex Digits();
}
