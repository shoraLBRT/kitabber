using System.Net;
using System.Text;
using Platform.Telegram.Contracts;

namespace Platform.Telegram.Gateway.Announcements;

/// <summary>
/// The text of an announcement (FR-TG-8, ADR-0257) in the HTML markup of the Bot API: the title in bold, the excerpt and
/// the link on lines of their own. The texts are escaped, so a post cannot add markup of its own; the preview of the link
/// shows the post's picture.
/// </summary>
public static class AnnouncementText
{
    /// <summary>The longest title kept: a longer one is cut with «…».</summary>
    public const int TitleLimit = 256;

    /// <summary>The longest excerpt kept: the whole message stays far below Telegram's 4096 characters.</summary>
    public const int ExcerptLimit = 1024;

    /// <summary>The message of <paramref name="command"/>.</summary>
    public static string Html(SendTelegramAnnouncement command)
    {
        ArgumentNullException.ThrowIfNull(command);
        var text = new StringBuilder();
        if (Cut(command.Title, TitleLimit) is { Length: > 0 } title)
        {
            text.Append("<b>").Append(WebUtility.HtmlEncode(title)).Append("</b>\n\n");
        }

        if (Cut(command.Excerpt, ExcerptLimit) is { Length: > 0 } excerpt)
        {
            text.Append(WebUtility.HtmlEncode(excerpt)).Append("\n\n");
        }

        var link = string.IsNullOrWhiteSpace(command.LinkText) ? command.Url.AbsoluteUri : command.LinkText.Trim();
        return text
            .Append("<a href=\"").Append(WebUtility.HtmlEncode(command.Url.AbsoluteUri)).Append("\">")
            .Append(WebUtility.HtmlEncode(link)).Append("</a>")
            .ToString();
    }

    private static string Cut(string? text, int limit)
    {
        var trimmed = text?.Trim() ?? string.Empty;
        return trimmed.Length <= limit ? trimmed : string.Concat(trimmed.AsSpan(0, limit - 1).TrimEnd(), "…");
    }
}
