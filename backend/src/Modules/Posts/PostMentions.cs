using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Platform.Modules.Posts;

/// <summary>
/// The mentions of a post (E05-21, ADR-0148): <c>&lt;a data-mention="&lt;blog id&gt;"&gt;&lt;/a&gt;</c> in the inline HTML
/// of its text fields (the fields of <see cref="PostText"/>), the blog's id alone, as the allow list keeps it. A code
/// block or a poll holds plain text, so a mention written there is no mention.
/// </summary>
public static partial class PostMentions
{
    /// <summary>At most this many mentioned blogs of a post notify, the first ones of the text.</summary>
    public const int MaxNotifiedPerPost = 20;

    /// <summary>The distinct blogs mentioned in a stored block document, in the order they first come.</summary>
    public static IReadOnlyList<Guid> OfBody(string body)
    {
        ArgumentNullException.ThrowIfNull(body);
        return OfBody(JsonNode.Parse(body) as JsonObject);
    }

    /// <summary>The distinct blogs mentioned in a parsed block document, in the order they first come.</summary>
    public static IReadOnlyList<Guid> OfBody(JsonObject? body) =>
        [.. PostText.InlineFields(body)
            .SelectMany(html => Mention().Matches(html))
            .Select(m => Guid.TryParse(m.Groups["id"].Value, out var id) ? id : Guid.Empty)
            .Where(id => id != Guid.Empty)
            .Distinct()];

    /// <summary>The blogs a post's mentions notify: the first <see cref="MaxNotifiedPerPost"/> of them.</summary>
    public static IReadOnlyList<Guid> Notified(string body) => [.. OfBody(body).Take(MaxNotifiedPerPost)];

    [GeneratedRegex("<a data-mention=\"(?<id>[0-9a-fA-F-]{36})\"", RegexOptions.CultureInvariant)]
    private static partial Regex Mention();
}
