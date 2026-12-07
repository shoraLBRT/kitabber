using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Posts.Contracts;

namespace Platform.Modules.Posts;

/// <summary>
/// One pass of the rating of blogs (E14-04, ADR-0206): for each period it sums the post ratings the hotness pass stored
/// (ADR-0086) by author, gives the places (<see cref="BlogRatingFormula"/>) and replaces the stored ones, all in one
/// transaction, so a reader never sees half a rating. One instance at a time: a pass holds a transaction-level advisory
/// lock, and a pass that does not get it does nothing.
/// </summary>
public sealed class BlogRatingCalculator(
    PostsDbContext db, IBlogRatingRules rules, IEnumerable<IFeedExclusionSource> exclusionSources, TimeProvider time)
{
    /// <summary>The key of the advisory lock of the passes.</summary>
    public const long LockKey = 0x626c6f6772617465; // "blograte"

    /// <summary>Runs a pass; <c>false</c> when another instance is running one.</summary>
    public async Task<bool> RunAsync(CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var locked = await db.Database
            .SqlQuery<bool>($"SELECT pg_try_advisory_xact_lock({LockKey}) AS \"Value\"")
            .SingleAsync(ct);
        if (!locked)
        {
            return false;
        }

        var now = time.GetUtcNow();
        var excluded = await rules.ExclusionsAsync(ct);
        // The posts moderation keeps out of every feed (#589). Which blogs and authors count is up to the rules above.
        var hidden = (await ReaderExclusions.ForGuestAsync(exclusionSources, ct)).Posts.ToList();
        await db.BlogRatings.ExecuteDeleteAsync(ct);
        foreach (var period in BlogRatingPeriods.Names)
        {
            var start = now - BlogRatingPeriods.Length(period);
            var current = await ScoresAsync(start, null, excluded, hidden, ct);
            var previous = await ScoresAsync(start - BlogRatingPeriods.Length(period), start, excluded, hidden, ct);
            db.BlogRatings.AddRange(BlogRatingFormula.Rank(current, previous).Select(p => new BlogRatingRow
            {
                Period = period,
                Place = p.Place,
                AccountId = p.Score.AccountId,
                PreviousPlace = p.PreviousPlace,
                Rating = p.Score.Rating,
                Posts = p.Score.Posts,
                ComputedAt = now,
            }));
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    // Every post of the author counts, wherever it is published: they are the posts of the personal blog. A repost is
    // someone else's post, and a post moderation holds, blocks or keeps out of the feeds is not shown in them.
    private async Task<List<BlogScore>> ScoresAsync(
        DateTimeOffset from, DateTimeOffset? to, BlogRatingExclusions excluded, List<Guid> hidden, CancellationToken ct)
    {
        var owners = excluded.Owners.ToList();
        var topics = excluded.Topics.ToList();
        var posts = db.Posts.AsNoTracking().Where(p =>
            p.Status == PostStatus.Published && p.PublishedAt >= from
            && p.RepostOfPostId == null && p.ModerationHeldAt == null && !hidden.Contains(p.Id)
            && !owners.Contains(p.AuthorAccountId) && !topics.Contains(p.BlogId));
        if (to is { } end)
        {
            posts = posts.Where(p => p.PublishedAt < end);
        }

        var scores = await posts
            .Join(db.Hotness.AsNoTracking(), p => p.Id, h => h.PostId, (p, h) => new { p.AuthorAccountId, h.Rating })
            .GroupBy(p => p.AuthorAccountId)
            .Select(g => new { AccountId = g.Key, Rating = g.Sum(p => (long)p.Rating), Posts = g.Count() })
            .Where(s => s.Rating > 0)
            .ToListAsync(ct);
        return [.. scores.Select(s => new BlogScore(s.AccountId, s.Rating, s.Posts))];
    }
}

/// <summary>
/// Runs a pass of the rating of blogs in the workers host when it starts and then every
/// <c>Posts:BlogRating:IntervalSeconds</c> (600 by default; 0 turns the passes off on this instance), ADR-0206. A failed
/// pass is logged and the places stay as they were; an invalid interval stops the host at the start.
/// </summary>
internal sealed partial class BlogRatingService(
    IServiceScopeFactory scopes, TimeProvider time, IConfiguration configuration, ILogger<BlogRatingService> log)
    : BackgroundService
{
    private readonly TimeSpan _interval = PostsSettings.ReadBlogRatingInterval(configuration);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_interval <= TimeSpan.Zero)
        {
            return;
        }

        using var timer = new PeriodicTimer(_interval, time);
        try
        {
            do
            {
                await RunAsync(stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The host is stopping; the next instance starts over.
        }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<BlogRatingCalculator>().RunAsync(ct);
        }
        catch (Exception error) when (error is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            LogPassFailed(log, error);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The pass of the rating of blogs failed; the places stay as they were")]
    private static partial void LogPassFailed(ILogger logger, Exception error);
}
