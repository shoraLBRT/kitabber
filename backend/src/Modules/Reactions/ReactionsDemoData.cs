using Microsoft.EntityFrameworkCore;
using Platform.Modules.Comments.Contracts;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Posts.Contracts;
using Platform.Seeding;

namespace Platform.Modules.Reactions;

/// <summary>
/// The demo reactions under the demo posts of a scaled seed (ADR-0009): people of the post's community react to the post
/// and to its comments. The reactions of a post depend only on the seed and the post's number, not on the other posts.
/// </summary>
public sealed class DemoReactions(SeedData data)
{
    /// <summary>The fewest reactions on a post; the most are everyone's of the community but the author's.</summary>
    public const int MinPerPost = 4;

    /// <summary>The most reactions on one comment.</summary>
    public const int MaxPerComment = 2;

    private const int _maxPerPost = IdentityDemo.AccountCount - 1;

    // Most people press the first picture; the rest of the set is there for the counters of every kind.
    private static readonly ReactionKind[] _kinds =
        [ReactionKind.Like, ReactionKind.Like, ReactionKind.Like, .. Enum.GetValues<ReactionKind>()];

    /// <summary>The reactions on the demo post <paramref name="post"/> and its comments, with the targets' authors.</summary>
    public IReadOnlyList<(Reaction Reaction, Guid Author)> Under(int post)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(post);
        var random = data.Random($"reaction:{post}");
        var postId = data.Id(PostsDemo.PostKind, post);
        var all = new List<(Reaction, Guid)>();
#pragma warning disable CA5394 // Demo data needs a repeatable sequence, not a secure one.
        Put(ReactionTarget.Post, postId, post, random.Next(MinPerPost, _maxPerPost + 1));
        for (var place = 0; place < CommentsDemo.CommentsPerPost; place++)
        {
            var comment = (post * CommentsDemo.CommentsPerPost) + place;
            Put(ReactionTarget.Comment, data.Id(CommentsDemo.CommentKind, comment), comment, random.Next(MaxPerComment + 1));
        }

        return all;

        // The author is AccountOf(community, number), so the people after it in the community are never the author.
        void Put(ReactionTarget target, Guid targetId, int number, int count)
        {
            var community = post / PostsDemo.Count;
            var author = data.Id(IdentityDemo.AccountKind, IdentityDemo.AccountOf(community, number));
            var first = random.Next(_maxPerPost);
            for (var i = 0; i < count; i++)
            {
                var person = IdentityDemo.AccountOf(community, number + 1 + ((first + i) % _maxPerPost));
                all.Add((Reaction.Put(
                    target,
                    targetId,
                    postId,
                    data.Id(IdentityDemo.AccountKind, person),
                    _kinds[random.Next(_kinds.Length)],
                    // After the post (an hour per number ago) and its comments, before now.
                    data.Now - TimeSpan.FromHours(post + 1) + TimeSpan.FromMinutes(30 + i)), author));
            }
        }
#pragma warning restore CA5394
    }
}

/// <summary>
/// Writes <see cref="DemoReactions"/> and the kept ratings they give (ADR-0081), only where they are missing. The default
/// scale has no demo reactions. It takes no locks of the targets: do not react on the stand while it is being seeded.
/// </summary>
public sealed class ReactionsDemoSeeder(ReactionsDbContext db) : IDemoSeeder
{
    private const int _postsPerBatch = 100;

    public string Name => ReactionsDbContext.Schema;

    public async Task<int> SeedAsync(SeedData data, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Scale == SeedData.DefaultScale)
        {
            return 0;
        }

        var demo = new DemoReactions(data);
        var added = 0;
        foreach (var posts in Enumerable.Range(0, PostsDemo.Count * data.Scale).Chunk(_postsPerBatch))
        {
            added += await AddMissingAsync([.. posts.SelectMany(demo.Under)], cancellationToken);
            db.ChangeTracker.Clear();
        }

        return added;
    }

    // One save per batch, so the reactions and their ratings appear together.
    private async Task<int> AddMissingAsync(List<(Reaction Reaction, Guid Author)> rows, CancellationToken ct)
    {
        var posts = rows.Select(r => r.Reaction.PostId).Distinct().ToList();
        var kept = await db.Reactions.AsNoTracking().Where(r => posts.Contains(r.PostId)).ToListAsync(ct);
        var known = kept.Select(r => (r.TargetKind, r.TargetId, r.AccountId)).ToHashSet();
        var missing = rows.Select(r => r.Reaction)
            .Where(r => !known.Contains((r.TargetKind, r.TargetId, r.AccountId))).ToList();
        db.Reactions.AddRange(missing);

        var values = kept.Concat(missing).GroupBy(r => (r.TargetKind, r.TargetId)).ToDictionary(
            g => g.Key,
            g => ReactionWeights.RatingOf(g.GroupBy(r => r.Kind).Select(k => KeyValuePair.Create(k.Key, k.Count()))));
        var ratings = await db.Ratings.Where(r => posts.Contains(r.PostId))
            .ToDictionaryAsync(r => (r.TargetKind, r.TargetId), ct);
        var added = missing.Count;
        foreach (var (reaction, author) in rows.DistinctBy(r => (r.Reaction.TargetKind, r.Reaction.TargetId)))
        {
            var target = (reaction.TargetKind, reaction.TargetId);
            if (ratings.TryGetValue(target, out var rating))
            {
                rating.Value = values[target];
                continue;
            }

            db.Ratings.Add(new Rating
            {
                TargetKind = reaction.TargetKind,
                TargetId = reaction.TargetId,
                PostId = reaction.PostId,
                Value = values[target],
                AuthorAccountId = author,
            });
            added++;
        }

        await db.SaveChangesAsync(ct);
        return added;
    }
}
