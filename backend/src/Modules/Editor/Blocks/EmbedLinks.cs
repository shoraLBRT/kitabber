using System.Text.RegularExpressions;
using System.Web;

namespace Platform.Modules.Editor.Blocks;

/// <summary>
/// A link of a service on the embed allow list (E05-14, ADR-0140), as the server recognised it.
/// </summary>
/// <param name="Service">The service's code: <c>youtube</c>, <c>vimeo</c>, <c>rutube</c>, <c>vk</c> or <c>telegram</c>.</param>
/// <param name="Id">The content's id within the service, checked by its own pattern.</param>
/// <param name="Url">The canonical link to the content on the service, built by the server.</param>
public sealed record EmbedLink(string Service, string Id, string Url);

/// <summary>
/// The allow list of the «Эмбед» block (E05-14, ADR-0140). The list is fixed in code: a link becomes an embed only when
/// its host and path match a service here, and the block keeps only the service and the content's id. The player's
/// address is built from them by the page (frontend/utils/embeds.ts), never taken from the author, a page or a provider.
/// </summary>
public static partial class EmbedLinks
{
    public const string YouTube = "youtube";
    public const string Vimeo = "vimeo";
    public const string RuTube = "rutube";
    public const string Vk = "vk";
    public const string Telegram = "telegram";

    /// <summary>The service of a block that shows a link the allow list does not embed, as a card.</summary>
    public const string Card = "link";

    /// <summary>The longest link a block keeps, as the link previews (ADR-0138).</summary>
    public const int MaxUrlLength = 2048;

    /// <summary>The services of the allow list, in the order the editor names them.</summary>
    public static IReadOnlyList<string> Services { get; } = [YouTube, RuTube, Vk, Telegram, Vimeo];

    // Telegram's own paths that are not public channels: their posts cannot be embedded.
    private static readonly HashSet<string> _telegramReserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "c", "s", "joinchat", "addstickers", "addemoji", "addtheme", "share", "proxy", "socks", "iv", "login", "bg",
        "setlanguage", "confirmphone", "invoice", "boost", "contact",
    };

    /// <summary>
    /// <paramref name="value"/> as an absolute http(s) link of at most <see cref="MaxUrlLength"/> characters, without a
    /// user name and without its fragment; otherwise null.
    /// </summary>
    public static Uri? ParseLink(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > MaxUrlLength
            || !Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
            || uri.UserInfo.Length > 0 || uri.IdnHost.Length == 0)
        {
            return null;
        }

        var link = new UriBuilder(uri) { Fragment = string.Empty }.Uri;
        return link.AbsoluteUri.Length <= MaxUrlLength ? link : null;
    }

    /// <summary>The service and content of <paramref name="value"/>, or null when it is not on the allow list.</summary>
    public static EmbedLink? Recognize(string? value)
    {
        if (ParseLink(value) is not { } url)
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
        var query = HttpUtility.ParseQueryString(url.Query);
        var (service, id) = host switch
        {
            "youtube.com" or "youtube-nocookie.com" => (YouTube, segments switch
            {
                ["watch"] => query["v"],
                ["shorts" or "embed" or "live", var value2, ..] => value2,
                _ => null,
            }),
            "youtu.be" => (YouTube, segments.FirstOrDefault()),
            "vimeo.com" => (Vimeo, segments is [var vimeo] ? vimeo : null),
            "player.vimeo.com" => (Vimeo, segments is ["video", var vimeo] ? vimeo : null),
            "rutube.ru" => (RuTube, segments switch
            {
                ["video" or "shorts", var value2, ..] => value2,
                ["play", "embed", var value2, ..] => value2,
                _ => null,
            }),
            "vk.com" or "vk.ru" or "vkvideo.ru" => (Vk, VkId(segments, query)),
            "t.me" or "telegram.me" => (Telegram, segments switch
            {
                ["s", var channel, var post] => $"{channel}/{post}",
                [var channel, var post] => $"{channel}/{post}",
                _ => null,
            }),
            _ => (string.Empty, null),
        };

        return id is null ? null : Of(service, id);
    }

    /// <summary>
    /// The embed of <paramref name="id"/> on <paramref name="service"/> with its canonical link, or null when the service
    /// is not on the allow list or the id does not match the service's pattern.
    /// </summary>
    public static EmbedLink? Of(string service, string id)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(id);
        switch (service)
        {
            case YouTube when YouTubeId().IsMatch(id):
                return new(service, id, $"https://www.youtube.com/watch?v={id}");
            case Vimeo when VimeoId().IsMatch(id):
                return new(service, id, $"https://vimeo.com/{id}");
            case RuTube when RuTubeId().IsMatch(id):
                var rutube = id.ToLowerInvariant();
                return new(service, rutube, $"https://rutube.ru/video/{rutube}/");
            case Vk when VkVideoId().IsMatch(id):
                return new(service, id, $"https://vkvideo.ru/video{id}");
            case Telegram when TelegramPost().Match(id) is { Success: true } post
                && !_telegramReserved.Contains(post.Groups[1].Value):
                var telegram = $"{post.Groups[1].Value.ToLowerInvariant()}/{post.Groups[2].Value}";
                return new(service, telegram, $"https://t.me/{telegram}");
            default:
                return null;
        }
    }

    // vk.com/video-1_2, vk.com/clip-1_2, vkvideo.ru/video-1_2, vk.com/video_ext.php?oid=-1&id=2 and a video opened over
    // a page (vk.com/videos-1?z=video-1_2/pl_-1_-2).
    private static string? VkId(string[] segments, System.Collections.Specialized.NameValueCollection query)
    {
        if (segments is ["video_ext.php"])
        {
            return query["oid"] is { } oid && query["id"] is { } video ? $"{oid}_{video}" : null;
        }

        var name = segments is [var single] && VkPath().Match(single) is { Success: true } path
            ? path
            : query["z"] is { } z && VkPath().Match(z.Split('/')[0]) is { Success: true } opened ? opened : null;
        return name is null ? null : $"{name.Groups[1].Value}_{name.Groups[2].Value}";
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{11}$")]
    private static partial Regex YouTubeId();

    [GeneratedRegex("^[0-9]{1,12}$")]
    private static partial Regex VimeoId();

    [GeneratedRegex("^[0-9A-Fa-f]{32}$")]
    private static partial Regex RuTubeId();

    [GeneratedRegex("^-?[0-9]{1,19}_[0-9]{1,19}$")]
    private static partial Regex VkVideoId();

    [GeneratedRegex("^(?:video|clip)(-?[0-9]{1,19})_([0-9]{1,19})$")]
    private static partial Regex VkPath();

    [GeneratedRegex("^([A-Za-z][A-Za-z0-9_]{3,31})/([0-9]{1,12})$")]
    private static partial Regex TelegramPost();
}
