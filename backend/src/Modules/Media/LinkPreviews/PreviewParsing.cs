using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Platform.Modules.Media.LinkPreviews;

/// <summary>
/// Turns a page's head or an oEmbed answer into a <see cref="LinkPreview"/> (ADR-0138): text is decoded, stripped of
/// control characters and cut to a length; addresses are resolved against the page and kept only when they are
/// absolute http(s) ones. Nothing else of the page survives.
/// </summary>
public static partial class PreviewParsing
{
    public const int MaxTitle = 300;
    public const int MaxDescription = 1000;
    public const int MaxName = 200;

    static PreviewParsing() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>The preview of the page <paramref name="url"/> from the start of its HTML.</summary>
    public static LinkPreview FromHtml(Uri url, string html, OEmbedMatch? provider = null)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(html);
        var end = html.IndexOf("</head", StringComparison.OrdinalIgnoreCase);
        var head = end >= 0 ? html[..end] : html;
        var meta = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match tag in MetaTag().Matches(head))
        {
            string? key = null, content = null;
            foreach (Match attribute in Attribute().Matches(tag.Value))
            {
                var name = attribute.Groups[1].Value.ToLowerInvariant();
                var value = attribute.Groups[2].Success ? attribute.Groups[2].Value
                    : attribute.Groups[3].Success ? attribute.Groups[3].Value
                    : attribute.Groups[4].Value;
                if (name is "property" or "name")
                {
                    key ??= value.Trim();
                }
                else if (name == "content")
                {
                    content = value;
                }
            }

            if (key is { Length: > 0 } && content is not null)
            {
                meta.TryAdd(key, content);
            }
        }

        var title = First(meta, "og:title", "twitter:title");
        if (title is null && TitleTag().Match(head) is { Success: true } match)
        {
            title = match.Groups[1].Value;
        }

        return new LinkPreview(
            url.AbsoluteUri,
            url.IdnHost,
            Text(title, MaxTitle),
            Text(First(meta, "og:description", "twitter:description", "description"), MaxDescription),
            Text(First(meta, "og:site_name", "application-name"), MaxName),
            Address(url, First(meta, "og:image:secure_url", "og:image", "og:image:url", "twitter:image", "twitter:image:src")),
            Text(First(meta, "author"), MaxName),
            provider?.Name,
            provider?.EmbedUrl);
    }

    /// <summary>
    /// The preview of <paramref name="url"/> from its oEmbed answer: title, author, provider and thumbnail only; the
    /// answer's <c>html</c> is dropped, the player comes from <paramref name="provider"/>.
    /// </summary>
    public static LinkPreview? FromOEmbed(Uri url, OEmbedMatch provider, ReadOnlySpan<byte> json)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(provider);
        try
        {
            var reader = new Utf8JsonReader(json, new JsonReaderOptions { MaxDepth = 8 });
            using var document = JsonDocument.ParseValue(ref reader);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            return new LinkPreview(
                url.AbsoluteUri,
                url.IdnHost,
                Text(StringOf(root, "title"), MaxTitle),
                null,
                Text(StringOf(root, "provider_name"), MaxName),
                Address(url, StringOf(root, "thumbnail_url")),
                Text(StringOf(root, "author_name"), MaxName),
                provider.Name,
                provider.EmbedUrl);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The text of a page's bytes: the charset of <c>Content-Type</c>, else of a <c>&lt;meta&gt;</c> near the start,
    /// else UTF-8. An unknown charset reads as UTF-8.
    /// </summary>
    public static string Decode(ReadOnlySpan<byte> bytes, string? charset)
    {
        if (string.IsNullOrWhiteSpace(charset))
        {
            var start = Encoding.Latin1.GetString(bytes[..Math.Min(bytes.Length, 2048)]);
            if (MetaCharset().Match(start) is { Success: true } match)
            {
                charset = match.Groups[1].Value;
            }
        }

        var encoding = Encoding.UTF8;
        if (!string.IsNullOrWhiteSpace(charset))
        {
            try
            {
                encoding = Encoding.GetEncoding(charset.Trim().Trim('"', '\''));
            }
            catch (ArgumentException)
            {
                encoding = Encoding.UTF8;
            }
        }

        return encoding.GetString(bytes).TrimStart('﻿');
    }

    private static string? First(Dictionary<string, string> meta, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (meta.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
        }

        return null;
    }

    private static string? StringOf(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>Decoded entities, no control characters, single spaces, at most <paramref name="max"/> characters.</summary>
    public static string? Text(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var decoded = WebUtility.HtmlDecode(value);
        var builder = new StringBuilder(Math.Min(decoded.Length, max + 1));
        var space = false;
        foreach (var c in decoded)
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c) || IsInvisible(c))
            {
                space = builder.Length > 0;
                continue;
            }

            if (space)
            {
                builder.Append(' ');
                space = false;
            }

            builder.Append(c);
            if (builder.Length > max)
            {
                break;
            }
        }

        if (builder.Length == 0)
        {
            return null;
        }

        if (builder.Length > max)
        {
            var cut = char.IsHighSurrogate(builder[max - 2]) ? max - 2 : max - 1;
            builder.Length = cut;
            builder.Append('…');
        }

        return builder.ToString();
    }

    /// <summary>
    /// The zero-width space, the line and paragraph separators and the bidirectional overrides: they hide or reorder
    /// text and are not printed.
    /// </summary>
    private static bool IsInvisible(char c) => (int)c is 0x200B or 0x2028 or 0x2029 or 0x202D or 0x202E;

    /// <summary>An absolute http(s) address from <paramref name="value"/> relative to the page, or null.</summary>
    public static string? Address(Uri page, string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > LinkUrls.MaxLength)
        {
            return null;
        }

        return Uri.TryCreate(page, WebUtility.HtmlDecode(value.Trim()), out var address)
            && (address.Scheme == Uri.UriSchemeHttps || address.Scheme == Uri.UriSchemeHttp)
            && address.UserInfo.Length == 0
            && address.AbsoluteUri.Length <= LinkUrls.MaxLength
                ? address.AbsoluteUri
                : null;
    }

    [GeneratedRegex(@"<meta\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex MetaTag();

    [GeneratedRegex(
        @"([a-zA-Z_:][-a-zA-Z0-9_:.]*)\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s""'>]+))",
        RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Attribute();

    [GeneratedRegex(@"<title\b[^>]*>([^<]*)</title", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex TitleTag();

    [GeneratedRegex(@"<meta\b[^>]*charset\s*=\s*[""']?([-a-zA-Z0-9_:.]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex MetaCharset();
}
