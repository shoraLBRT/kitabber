using Microsoft.EntityFrameworkCore;
using Platform.Modules.Media.Contracts;

namespace Platform.Modules.Posts;

/// <summary>
/// The files posts name (E06-13, ADR-0193): covers and any string of a document — image, gallery, video, audio, file,
/// link-card and person-card blocks alike — in every post, draft or deleted, and in every stored version. A document is
/// matched by its string values rather than by block types, so a block added later is covered without a change here,
/// and a text that happens to hold the identifier only keeps a file longer.
/// </summary>
public sealed class PostMediaReferences(PostsDbContext db) : IMediaReferences
{
    public async Task<IReadOnlySet<Guid>> FindReferencedAsync(
        IReadOnlyCollection<Guid> mediaIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(mediaIds);
        if (mediaIds.Count == 0)
        {
            return new HashSet<Guid>();
        }

        var ids = mediaIds.Distinct().ToList();
        var found = await db.Posts.IgnoreQueryFilters().AsNoTracking()
            .Where(p => p.CoverMediaId != null && ids.Contains(p.CoverMediaId.Value))
            .Select(p => p.CoverMediaId!.Value)
            .Union(db.PostVersions.AsNoTracking()
                .Where(v => v.CoverMediaId != null && ids.Contains(v.CoverMediaId.Value))
                .Select(v => v.CoverMediaId!.Value))
            .Union(db.PostAudios.AsNoTracking()
                .Where(a => a.MediaId != null && ids.Contains(a.MediaId.Value))
                .Select(a => a.MediaId!.Value))
            .ToListAsync(cancellationToken);
        var texts = ids.Select(id => id.ToString("D")).ToArray();
        var named = await db.Database.SqlQuery<string>($$"""
            SELECT DISTINCT lower(s #>> '{}') AS "Value"
            FROM posts.posts p, jsonb_path_query(p.body, 'strict $.** ? (@.type() == "string")') s
            WHERE lower(s #>> '{}') = ANY({{texts}})
            UNION
            SELECT DISTINCT lower(s #>> '{}')
            FROM posts.post_versions v, jsonb_path_query(v.body, 'strict $.** ? (@.type() == "string")') s
            WHERE lower(s #>> '{}') = ANY({{texts}})
            """).ToListAsync(cancellationToken);
        var result = found.ToHashSet();
        result.UnionWith(named.Select(Guid.Parse));
        return result;
    }
}
