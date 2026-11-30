using System.Text.RegularExpressions;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Preferences.Contracts;

namespace Platform.Modules.Comments;

/// <summary>A blog a comment mentions, as it is now (E09-11, ADR-0165): the reader's page draws the mention from it.</summary>
/// <param name="Id">The blog's identifier, the one the mention holds.</param>
/// <param name="Name">The blog's name; <c>null</c> until the owner sets it.</param>
/// <param name="Nickname">The short address without <c>@</c>; <c>null</c> until the owner sets it.</param>
public sealed record CommentMentionView(Guid Id, string? Name, string? Nickname);

/// <summary>
/// The mentions of a comment (E09-11, ADR-0165). A comment's text is plain text, and a mention in it is the markup of a
/// post's mention (ADR-0148), <c>&lt;a data-mention="&lt;blog id&gt;"&gt;&lt;/a&gt;</c>: the blog's id alone. What the
/// client wrote inside the tag (the name it showed) is dropped when the text is kept, so the reader always sees the
/// blog's current name. Any other text, a tag that looks like HTML too, stays as it was written.
/// </summary>
public static partial class CommentMentions
{
    /// <summary>At most this many mentioned blogs of a comment notify, the first ones of the text.</summary>
    public const int MaxNotifiedPerComment = 10;

    /// <summary>The text with every mention reduced to the blog's id, in the stored form.</summary>
    public static string Normalize(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Written().Replace(text, m => Markup(Guid.Parse(m.Groups["id"].Value)));
    }

    /// <summary>The stored form of a mention of <paramref name="blogId"/>.</summary>
    public static string Markup(Guid blogId) => $"<a data-mention=\"{blogId:D}\"></a>";

    /// <summary>The distinct blogs a stored text mentions, in the order they first come.</summary>
    public static IReadOnlyList<Guid> OfText(string? text) =>
        string.IsNullOrEmpty(text)
            ? []
            : [.. Stored().Matches(text).Select(m => Guid.Parse(m.Groups["id"].Value)).Distinct()];

    /// <summary>The blogs a comment's mentions notify: the first <see cref="MaxNotifiedPerComment"/> of them.</summary>
    public static IReadOnlyList<Guid> Notified(string? text) => [.. OfText(text).Take(MaxNotifiedPerComment)];

    /// <summary>
    /// The text for a place that shows plain text (a card's excerpt, a list of comments): each mention becomes <c>@</c>
    /// and the blog's current name, else its nickname; a blog that is gone becomes «удалённый аккаунт».
    /// </summary>
    public static string PlainText(string text, IReadOnlyDictionary<Guid, CommentMentionView> mentions)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(mentions);
        return Stored().Replace(text, m =>
            mentions.TryGetValue(Guid.Parse(m.Groups["id"].Value), out var blog)
                ? "@" + (string.IsNullOrWhiteSpace(blog.Name) ? blog.Nickname ?? "Без имени" : blog.Name.Trim())
                : "удалённый аккаунт");
    }

    /// <summary>The blogs <paramref name="texts"/> mention, with their names as they are now: one call to Blogs.</summary>
    public static async Task<IReadOnlyDictionary<Guid, CommentMentionView>> ViewsAsync(
        IBlogDirectory blogs, IEnumerable<string?> texts, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(blogs);
        ArgumentNullException.ThrowIfNull(texts);
        var ids = texts.SelectMany(OfText).Distinct().ToList();
        if (ids.Count == 0)
        {
            return new Dictionary<Guid, CommentMentionView>();
        }

        var cards = await blogs.CardsAsync(ids, [], ct);
        return cards.ToDictionary(c => c.Id, c => new CommentMentionView(c.Id, c.Name, c.Nickname));
    }

    /// <summary>The mentions of one text out of the views of a page.</summary>
    public static IReadOnlyDictionary<Guid, CommentMentionView> Of(
        string? text, IReadOnlyDictionary<Guid, CommentMentionView> views) =>
        OfText(text).Where(views.ContainsKey).ToDictionary(id => id, id => views[id]);

    /// <summary>
    /// Who the mentions of <paramref name="blogIds"/> by <paramref name="author"/> notify: the owners of those personal
    /// blogs, never a topic, never the author, and not the people the author blocked (the black list works both ways;
    /// the recipient's own list is the notification writer's).
    /// </summary>
    public static async Task<IReadOnlyList<Guid>> RecipientsAsync(
        IBlogDirectory blogs, IBlockList blocks, Guid author, IReadOnlyList<Guid> blogIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(blogs);
        ArgumentNullException.ThrowIfNull(blocks);
        ArgumentNullException.ThrowIfNull(blogIds);
        if (blogIds.Count == 0)
        {
            return [];
        }

        var owners = (await blogs.CardsAsync(blogIds, [], ct))
            .Where(c => c.Kind == BlogKind.Personal && c.OwnerAccountId is not null)
            .ToDictionary(c => c.Id, c => c.OwnerAccountId!.Value);
        var blocked = await blocks.BlockedByAsync(author, ct);
        return
        [
            .. blogIds
                .Where(owners.ContainsKey)
                .Select(id => owners[id])
                .Where(account => account != author && !blocked.Contains(account))
                .Distinct(),
        ];
    }

    // A mention as a client may write it: the id and, inside, the name it showed (no tags inside).
    [GeneratedRegex(
        "<a data-mention=\"(?<id>[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})\">[^<]*</a>",
        RegexOptions.CultureInvariant)]
    private static partial Regex Written();

    [GeneratedRegex(
        "<a data-mention=\"(?<id>[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})\"></a>",
        RegexOptions.CultureInvariant)]
    private static partial Regex Stored();
}
