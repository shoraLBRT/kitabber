using System.Globalization;
using Platform.Telegram.Contracts;

namespace Platform.Telegram.Conversion;

/// <summary>Links a person opens in Telegram: they are pages of <c>t.me</c>, not calls of Telegram's API.</summary>
public static class TelegramLinks
{
    /// <summary>
    /// The message in its chat: <c>t.me/&lt;name&gt;/&lt;number&gt;</c> for a public chat, <c>t.me/c/&lt;id&gt;/&lt;number&gt;</c>
    /// for a private one, which only its members open. The id of a private link is the chat's id without <c>-100</c>.
    /// </summary>
    public static Uri Message(TelegramChat chat, int messageId)
    {
        ArgumentNullException.ThrowIfNull(chat);
        var number = messageId.ToString(CultureInfo.InvariantCulture);
        if (!string.IsNullOrWhiteSpace(chat.Username))
        {
            return new Uri($"https://t.me/{Uri.EscapeDataString(chat.Username.Trim().TrimStart('@'))}/{number}");
        }

        var id = chat.Id.ToString(CultureInfo.InvariantCulture);
        id = id.StartsWith("-100", StringComparison.Ordinal) ? id[4..] : id.TrimStart('-');
        return new Uri($"https://t.me/c/{id}/{number}");
    }
}
