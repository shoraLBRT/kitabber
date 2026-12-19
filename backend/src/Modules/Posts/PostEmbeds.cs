using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Media.Contracts;
using Platform.Modules.Moderation.Contracts;

namespace Platform.Modules.Posts;

/// <summary>
/// The card of a post embedded in another one (E05-20, ADR-0160), as it is now for the reader. The block stores only
/// the post's id; the card is read with the host post, so a renamed, deleted or unpublished post shows as it is now.
/// </summary>
/// <param name="Id">
/// The post the card leads to: the embedded post, or the original when the block names a repost (ADR-0160).
/// </param>
/// <param name="State">
/// <c>shown</c> — the card; <c>unpublished</c> — the author took the post off (ADR-0155), drawn as «Пост снят с
/// публикации»; <c>hidden</c> — the reader may not see it (a blocked author, ADR-0091, a profile hidden from guests,
/// ADR-0128, or a post blocked on a request of an authority, ADR-0191), drawn as «Пост недоступен». Only a shown card has the fields below. A deleted post has no card at all
/// and is drawn as «Пост удалён».
/// </param>
/// <param name="Title">The post's title; <c>null</c> without one.</param>
/// <param name="Slug">The title as an address segment (ADR-0041); <c>null</c> without a title.</param>
/// <param name="Blog">The blog the post is in, for its address and a topic's name.</param>
/// <param name="Author">The personal blog of the post's author, with the name and the avatar.</param>
/// <param name="Image">The post's cover, or else its first picture; <c>null</c> without either.</param>
/// <param name="Excerpt">The beginning of the post's text, at most 300 characters and «…» when it is longer.</param>
/// <param name="PublishedAt">When the post was first published.</param>
/// <param name="AuthorAccountId">
/// The post's author, for the rules of the reader (ADR-0160): it is kept with the card in the feeds' cache, and the
/// card of a blocked author becomes <c>hidden</c> after the cache.
/// </param>
public sealed record EmbeddedPostView(
    Guid Id,
    string State,
    string? Title = null,
    string? Slug = null,
    FeedBlogView? Blog = null,
    FeedBlogView? Author = null,
    PostCoverView? Image = null,
    string Excerpt = "",
    DateTimeOffset? PublishedAt = null,
    Guid? AuthorAccountId = null);

/// <summary>
/// Reads the embedded posts of a page of posts at once (ADR-0160): one query for the posts, one more for the originals
/// when some are reposts; their blogs and pictures join the reads the host posts make anyway.
/// </summary>
internal static class PostEmbeds
{
    public const string Shown = "shown";
    public const string Unpublished = "unpublished";
    public const string Hidden = "hidden";

    /// <summary>The longest excerpt of a card, in characters.</summary>
    public const int ExcerptLength = 300;

    /// <summary>The ids the <c>embeddedPost</c> blocks of <paramref name="body"/> name, in reading order.</summary>
    public static IEnumerable<Guid> IdsOf(JsonObject body)
    {
        if (body["blocks"] is not JsonArray blocks)
        {
            yield break;
        }

        foreach (var block in blocks)
        {
            if (block?["type"]?.GetValue<string>() == "embeddedPost"
                && block["data"]?["post"]?.GetValue<string>() is { } post
                && Guid.TryParse(post, out var id))
            {
                yield return id;
            }
        }
    }

    /// <summary>
    /// The posts <paramref name="ids"/> name, keyed by the id asked, each with the row its card is drawn from: the
    /// post itself, or the original of a repost. A deleted post, a never published draft and a repost whose original
    /// is gone are left out.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, Post>> RowsAsync(
        IReadOnlyCollection<Guid> ids, PostsDbContext db, CancellationToken ct)
    {
        if (ids.Count == 0)
        {
            return new Dictionary<Guid, Post>();
        }

        // The query filter of PostsDbContext leaves deleted posts out.
        var rows = await db.Posts.AsNoTracking()
            .Where(p => ids.Contains(p.Id) && (p.Status == PostStatus.Published || p.PublishedAt != null))
            .ToListAsync(ct);
        var originalIds = rows.Select(r => r.RepostOfPostId).OfType<Guid>().Distinct().ToList();
        var originals = originalIds.Count == 0
            ? new Dictionary<Guid, Post>()
            : await db.Posts.AsNoTracking()
                .Where(p => originalIds.Contains(p.Id) && (p.Status == PostStatus.Published || p.PublishedAt != null))
                .ToDictionaryAsync(p => p.Id, ct);
        var found = new Dictionary<Guid, Post>();
        foreach (var row in rows)
        {
            if (row.RepostOfPostId is not { } of)
            {
                found[row.Id] = row;
            }
            else if (originals.TryGetValue(of, out var original))
            {
                found[row.Id] = original;
            }
        }

        return found;
    }

    /// <summary>The picture of a card: the cover, or else the first picture of the body.</summary>
    public static Guid? ImageOf(Post post) =>
        post.CoverMediaId ?? PostImages.MediaIds(JsonNode.Parse(post.Body)!.AsObject())
            .Select(m => (Guid?)m.MediaId)
            .FirstOrDefault();

    /// <summary>
    /// The card of <paramref name="post"/>, never with its own embedded posts: a card shows only an excerpt, so cards
    /// do not nest (ADR-0160).
    /// </summary>
    public static EmbeddedPostView Card(
        Post post,
        IReadOnlyDictionary<Guid, BlogCard> blogsById,
        IReadOnlyDictionary<Guid, BlogCard> personalByOwner,
        IReadOnlyDictionary<Guid, PostCoverView> images)
    {
        if (post.Status != PostStatus.Published)
        {
            return new(post.Id, Unpublished);
        }

        return new(
            post.Id,
            Shown,
            post.Title,
            PostSlug.From(post.Title),
            blogsById.GetValueOrDefault(post.BlogId) is { } blog ? FeedPostViews.View(blog) : null,
            personalByOwner.GetValueOrDefault(post.AuthorAccountId) is { } author ? FeedPostViews.View(author) : null,
            ImageOf(post) is { } image ? images.GetValueOrDefault(image) : null,
            Excerpt(PostText.Of(JsonNode.Parse(post.Body)!.AsObject()).ReplaceLineEndings(" ")),
            post.PublishedAt,
            post.AuthorAccountId);
    }

    /// <summary>The cards of <paramref name="posts"/> in their order, the blogs and the pictures read at once.</summary>
    public static async Task<IReadOnlyList<EmbeddedPostView>> CardsAsync(
        IReadOnlyCollection<Post> posts, IBlogDirectory blogs, IMediaLibrary media, CancellationToken ct)
    {
        if (posts.Count == 0)
        {
            return [];
        }

        var found = await blogs.CardsAsync(
            [.. posts.Select(p => p.BlogId).Distinct()], [.. posts.Select(p => p.AuthorAccountId).Distinct()], ct);
        var blogsById = found.DistinctBy(c => c.Id).ToDictionary(c => c.Id);
        var personalByOwner = found
            .Where(c => c.Kind == BlogKind.Personal && c.OwnerAccountId is not null)
            .GroupBy(c => c.OwnerAccountId!.Value)
            .ToDictionary(g => g.Key, g => g.First());
        var images = await PostImages.CoversAsync(posts.Select(ImageOf).OfType<Guid>(), media, ct);
        return [.. posts.Select(p => Card(p, blogsById, personalByOwner, images))];
    }

    /// <summary>
    /// <paramref name="view"/> as <paramref name="hiddenAuthors"/> may see it: the cards of their posts become
    /// <c>hidden</c> (ADR-0160). The feeds apply it after their cache, the post page to its one post.
    /// </summary>
    public static PostView ForReader(
        PostView view, IReadOnlySet<Guid> hiddenAuthors, IReadOnlySet<Guid>? unavailable = null)
    {
        ArgumentNullException.ThrowIfNull(view);
        view = WithoutBlockedLinks(view, unavailable);
        if (view.EmbeddedPosts is not { Count: > 0 } embedded || !embedded.Any(IsHidden))
        {
            return view;
        }

        return view with
        {
            EmbeddedPosts = embedded.ToDictionary(
                e => e.Key,
                e => IsHidden(e) ? new EmbeddedPostView(e.Value.Id, Hidden) : e.Value),
        };

        // The key is the post the block names, the card's id its original when the block names a repost (ADR-0160).
        bool IsHidden(KeyValuePair<Guid, EmbeddedPostView> card) =>
            (card.Value.AuthorAccountId is { } author && hiddenAuthors.Contains(author))
            || (unavailable is not null && (unavailable.Contains(card.Key) || unavailable.Contains(card.Value.Id)));
    }

    /// <summary>
    /// <paramref name="views"/> with the cards of the posts blocked on a request of an authority hidden (ADR-0191, #563),
    /// asked about at once. The cached pages of the feeds do it after the cache, by <c>FeedExclusions.Unavailable</c>.
    /// </summary>
    public static async Task<IReadOnlyList<PostView>> WithoutBlockedAsync(
        IReadOnlyList<PostView> views, PostsDbContext db, ILegalBlocks legalBlocks, CancellationToken ct)
    {
        var linked = views.SelectMany(v => LinkedIdsOf(v.Body)).ToHashSet();
        var reposts = await RepostsAmongAsync(linked, db, ct);
        var embedded = views.SelectMany(v => v.EmbeddedPosts ?? new Dictionary<Guid, EmbeddedPostView>())
            .SelectMany(e => new[] { e.Key, e.Value.Id })
            .Concat(linked)
            .Concat(reposts.Values)
            .Distinct()
            .ToList();
        var blocked = await legalBlocks.AmongAsync(embedded, ct);
        if (blocked.Count == 0)
        {
            return views;
        }

        var unavailable = WithReposts(blocked, reposts);
        return [.. views.Select(v => ForReader(v, new HashSet<Guid>(), unavailable))];
    }

    /// <summary>
    /// The reposts among the posts <paramref name="linked"/> names, each with its original (#721). A deleted repost is one
    /// too: the link card still keeps the title of the original.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, Guid>> RepostsAmongAsync(
        IEnumerable<Guid> linked, PostsDbContext db, CancellationToken ct)
    {
        var ids = linked.Distinct().ToList();
        return ids.Count == 0
            ? new Dictionary<Guid, Guid>()
            : await db.Posts.IgnoreQueryFilters().AsNoTracking()
                .Where(p => ids.Contains(p.Id) && p.RepostOfPostId != null)
                .ToDictionaryAsync(p => p.Id, p => p.RepostOfPostId!.Value, ct);
    }

    /// <summary><paramref name="blocked"/> with those of <paramref name="reposts"/> whose original is in it.</summary>
    public static HashSet<Guid> WithReposts(IReadOnlySet<Guid> blocked, IReadOnlyDictionary<Guid, Guid> reposts) =>
        [.. blocked, .. reposts.Where(r => blocked.Contains(r.Value)).Select(r => r.Key)];

    /// <summary>
    /// Puts back into <paramref name="document"/>, an edit made from <paramref name="stored"/>, the link cards that were
    /// hidden from the editor by a legal block (ADR-0191, #721): a block that has the id of a stored link card and comes as
    /// the embedded post that card leads to is the replacement of <see cref="ForReader"/>, so the stored block is kept as it
    /// was. Whether the block still holds does not matter: it may have been lifted while the editor was open.
    /// </summary>
    public static void KeepHiddenLinks(JsonObject document, JsonObject stored)
    {
        if (document["blocks"] is not JsonArray blocks || stored["blocks"] is not JsonArray before)
        {
            return;
        }

        for (var i = 0; i < blocks.Count; i++)
        {
            if (blocks[i]?["type"]?.GetValue<string>() == "embeddedPost"
                && blocks[i]!["id"]?.GetValue<string>() is { } id
                && Guid.TryParse(blocks[i]!["data"]?["post"]?.GetValue<string>(), out var post)
                && before.FirstOrDefault(b => b?["id"]?.GetValue<string>() == id) is { } link
                && LinkedPostOf(link) == post)
            {
                blocks[i] = link.DeepClone();
            }
        }
    }

    /// <summary>
    /// The post of the platform a link card names (#624): the block <c>link</c> (ADR-0144) or an <c>embed</c> shown as a
    /// card (ADR-0140) whose address ends with a post's <c>&lt;id&gt;</c> or <c>&lt;id&gt;-&lt;slug&gt;</c>, as the
    /// editor recognises the address of a post (ADR-0160). The host is not checked: the server does not know the site's
    /// public origin, and an id of 128 random bits names no other site's page by chance.
    /// </summary>
    public static Guid? LinkedPostOf(JsonNode? block)
    {
        var type = block?["type"]?.GetValue<string>();
        var data = block?["data"];
        if (data is null || (type != "link" && (type != "embed" || data["service"]?.GetValue<string>() != "link"))
            || data["url"]?.GetValue<string>() is not { } url
            || !Uri.TryCreate(url, UriKind.Absolute, out var link))
        {
            return null;
        }

        var last = link.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
        return last is { Length: >= 36 } && (last.Length == 36 || last[36] == '-')
            && Guid.TryParseExact(last.AsSpan(0, 36), "D", out var id)
                ? id
                : null;
    }

    /// <summary>The posts of the platform the link cards of <paramref name="body"/> name (#624).</summary>
    public static IEnumerable<Guid> LinkedIdsOf(JsonObject body) =>
        body["blocks"] is JsonArray blocks ? blocks.Select(LinkedPostOf).OfType<Guid>() : [];

    // A link card keeps the title, the text and the picture of the page it leads to as they were when it was saved
    // (ADR-0144). When it leads to a post that is unavailable to everyone (blocked on a request of an authority,
    // ADR-0191, #624) or to a repost of one (#721), the reader gets the block as an embedded post with the card «Пост недоступен» instead, and the
    // pictures only that card had leave the answer. The stored body is not changed, so lifting the block brings the card
    // back, and so does a save made from such an answer (KeepHiddenLinks); the body of a cached view is copied, never changed.
    private static PostView WithoutBlockedLinks(PostView view, IReadOnlySet<Guid>? unavailable)
    {
        if (unavailable is not { Count: > 0 } || view.Body["blocks"] is not JsonArray stored
            || !stored.Any(b => LinkedPostOf(b) is { } id && unavailable.Contains(id)))
        {
            return view;
        }

        var body = view.Body.DeepClone().AsObject();
        var blocks = (JsonArray)body["blocks"]!;
        var hidden = new HashSet<Guid>();
        for (var i = 0; i < blocks.Count; i++)
        {
            if (LinkedPostOf(blocks[i]) is { } id && unavailable.Contains(id))
            {
                hidden.Add(id);
                blocks[i] = new JsonObject
                {
                    ["id"] = blocks[i]!["id"]?.DeepClone(),
                    ["type"] = "embeddedPost",
                    ["data"] = new JsonObject { ["post"] = id.ToString("D") },
                };
            }
        }

        var kept = PostImages.MediaIds(body).Select(m => m.MediaId).ToHashSet();
        var first = PostImages.MediaIds(view.Body).Select(m => (Guid?)m.MediaId).FirstOrDefault();
        var embedded = new Dictionary<Guid, EmbeddedPostView>(
            view.EmbeddedPosts ?? new Dictionary<Guid, EmbeddedPostView>());
        foreach (var id in hidden)
        {
            embedded[id] = new EmbeddedPostView(id, Hidden);
        }

        return view with
        {
            Body = body,
            Images = view.Images.Where(e => kept.Contains(e.Key)).ToDictionary(),
            ImagePreviews = view.ImagePreviews.Where(e => kept.Contains(e.Key)).ToDictionary(),
            ImageLoops = view.ImageLoops?.Where(e => kept.Contains(e.Key)).ToDictionary(),
            EmbeddedPosts = embedded,

            // Without a cover, the picture of the post's link is its first picture (ADR-0207): it may be the card's.
            OpenGraphImage = view.Cover is null && first is { } picture && !kept.Contains(picture)
                ? null
                : view.OpenGraphImage,
        };
    }

    // The beginning of the text, cut as the best comment of a card is (ADR-0062).
    private static string Excerpt(string text)
    {
        if (text.Length <= ExcerptLength)
        {
            return text;
        }

        var length = char.IsHighSurrogate(text[ExcerptLength - 1]) ? ExcerptLength - 1 : ExcerptLength;
        return string.Concat(text.AsSpan(0, length).TrimEnd(), "…");
    }
}
