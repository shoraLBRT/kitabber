using Microsoft.EntityFrameworkCore;
using Platform.Modules.Posts.Contracts;

namespace Platform.Modules.Posts;

/// <summary>What made a version of a post (E07-09, ADR-0156).</summary>
public enum PostVersionKind
{
    /// <summary>The post was published for the first time.</summary>
    Published = 1,

    /// <summary>The author saved an edit of the published post.</summary>
    Edited = 2,

    /// <summary>The post was taken off and published again (ADR-0155).</summary>
    Republished = 3,

    /// <summary>The author brought an earlier version back: a new version, history is never rewritten.</summary>
    Restored = 4,
}

/// <summary>
/// A version of a post's published content (E07-09, ADR-0156): the server's cleaned block document, the title, the cover
/// and who may comment, as they were when the post was published or a saved edit of the published post was made.
/// Autosaves of a draft make no versions. Only the author reads them; a post keeps the last
/// <see cref="PostVersions.Cap"/>.
/// </summary>
public sealed class PostVersion
{
    public Guid Id { get; init; }

    public Guid PostId { get; init; }

    /// <summary>1 for the first version of the post, one more for each next; numbers are never reused.</summary>
    public int Number { get; init; }

    public PostVersionKind Kind { get; init; }

    /// <summary>For a <see cref="PostVersionKind.Restored"/> version, the number of the version brought back.</summary>
    public int? RestoredFrom { get; init; }

    /// <summary>The post's <see cref="Post.Revision"/> the version was taken at.</summary>
    public int Revision { get; init; }

    public string? Title { get; init; }

    /// <summary>The cleaned block document as JSON, exactly as the post stored it.</summary>
    public string Body { get; init; } = string.Empty;

    public Guid? CoverMediaId { get; init; }

    public PostCommentPolicy CommentPolicy { get; init; } = PostCommentPolicy.Everyone;

    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>The co-author whose edit made the version (E07-13, ADR-0232); <c>null</c> when the author made it.</summary>
    public Guid? CoAuthorAccountId { get; init; }

    /// <summary>The version of what <paramref name="post"/> holds now.</summary>
    public static PostVersion Of(
        Post post,
        int number,
        PostVersionKind kind,
        DateTimeOffset at,
        int? restoredFrom = null,
        Guid? coAuthorAccountId = null)
    {
        ArgumentNullException.ThrowIfNull(post);
        return new PostVersion
        {
            Id = Guid.CreateVersion7(at),
            PostId = post.Id,
            Number = number,
            Kind = kind,
            RestoredFrom = kind == PostVersionKind.Restored ? restoredFrom : null,
            Revision = post.Revision,
            Title = post.Title,
            Body = post.Body,
            CoverMediaId = post.CoverMediaId,
            CommentPolicy = post.CommentPolicy,
            CreatedAt = at,
            CoAuthorAccountId = coAuthorAccountId,
        };
    }
}

/// <summary>How the versions of a post are kept (E07-09, ADR-0156).</summary>
public static class PostVersions
{
    /// <summary>How many versions a post keeps: the oldest goes when one more is made.</summary>
    public const int Cap = 50;

    /// <summary>The names of <see cref="PostVersionKind"/> in the API.</summary>
    public static readonly IReadOnlyDictionary<PostVersionKind, string> KindNames =
        new Dictionary<PostVersionKind, string>
        {
            [PostVersionKind.Published] = "published",
            [PostVersionKind.Edited] = "edited",
            [PostVersionKind.Republished] = "republished",
            [PostVersionKind.Restored] = "restored",
        };

    /// <summary>
    /// The state of a published post before its first edit, for a post published before versions were kept: its first
    /// version, dated by its publication. <c>null</c> when the post already has versions or is not published.
    /// </summary>
    public static async Task<PostVersion?> BaselineAsync(PostsDbContext db, Post post, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(post);
        if (post.Status != PostStatus.Published || post.PublishedAt is not { } publishedAt
            || await db.PostVersions.AnyAsync(v => v.PostId == post.Id, ct))
        {
            return null;
        }

        return PostVersion.Of(post, 1, PostVersionKind.Published, publishedAt);
    }

    /// <summary>
    /// Adds the version of what <paramref name="post"/> holds now to the change, after <paramref name="baseline"/> when
    /// there is one, and drops the versions beyond <see cref="Cap"/>; the caller saves.
    /// </summary>
    public static async Task RecordAsync(
        PostsDbContext db,
        Post post,
        PostVersionKind kind,
        DateTimeOffset now,
        PostVersion? baseline = null,
        int? restoredFrom = null,
        Guid? coAuthorAccountId = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(post);
        var last = baseline?.Number
            ?? await db.PostVersions.Where(v => v.PostId == post.Id).MaxAsync(v => (int?)v.Number, ct)
            ?? 0;
        if (baseline is not null)
        {
            db.PostVersions.Add(baseline);
        }

        var number = last + 1;
        db.PostVersions.Add(PostVersion.Of(post, number, kind, now, restoredFrom, coAuthorAccountId));
        var dropped = await db.PostVersions
            .Where(v => v.PostId == post.Id && v.Number <= number - Cap)
            .ToListAsync(ct);
        db.PostVersions.RemoveRange(dropped);
    }
}
