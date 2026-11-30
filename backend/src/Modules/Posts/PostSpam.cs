using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Platform.Http.Problems;
using Platform.Modules.Moderation.Contracts;

namespace Platform.Modules.Posts;

/// <summary>
/// What the antispam of the Moderation module (E15-08, ADR-0172) is given of a post: its title and the text of its
/// blocks (<see cref="PostText"/>), and its links — the <c>href</c> of the inline HTML and the addresses of link and
/// embed blocks. It is asked before a draft is published and before an edit of a published post is saved.
/// </summary>
public static partial class PostSpam
{
    /// <summary>The request of the check of <paramref name="post"/> as it is about to be saved.</summary>
    public static SpamCheckRequest Request(Post post)
    {
        ArgumentNullException.ThrowIfNull(post);
        var body = JsonNode.Parse(post.Body) as JsonObject;
        var text = string.IsNullOrWhiteSpace(post.Title) ? PostText.Of(body) : post.Title + "\n" + PostText.Of(body);
        return new SpamCheckRequest(
            SpamContentKinds.Post, post.Id, post.Id, post.AuthorAccountId, text, [.. Links(body)]);
    }

    /// <summary>The links of a block document: the inline links, and the addresses of link and embed blocks.</summary>
    public static IEnumerable<string> Links(JsonObject? body)
    {
        foreach (var html in PostText.InlineFields(body))
        {
            foreach (Match link in HrefPattern().Matches(html))
            {
                yield return WebUtility.HtmlDecode(link.Groups[1].Value);
            }
        }

        if (body?["blocks"] is not JsonArray blocks)
        {
            yield break;
        }

        foreach (var block in blocks.OfType<JsonObject>())
        {
            if (block["type"] is JsonValue type && type.TryGetValue<string>(out var name) && name is ("link" or "embed")
                && block["data"]?["url"] is JsonValue url && url.TryGetValue<string>(out var address))
            {
                yield return address;
            }
        }
    }

    /// <summary>The refusal of a post the antispam rejected: 422 with a neutral message.</summary>
    public static IResult Refusal(SpamVerdict verdict)
    {
        ArgumentNullException.ThrowIfNull(verdict);
        return ApiProblems.Unprocessable(verdict.Code ?? SpamVerdict.SpamRejectedCode, verdict.Message);
    }

    [GeneratedRegex("""href\s*=\s*["']([^"']*)["']""", RegexOptions.IgnoreCase)]
    private static partial Regex HrefPattern();
}
