using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Platform.Http.Pagination;
using Platform.Modules.Posts.Contracts;

namespace Platform.Modules.Posts;

/// <summary>
/// One post a signed-in person opened (E08-10, FR-FEED, ADR-0195): the history behind «Скрывать просмотренные» and the
/// feed «Просмотренные». One row per account and post with the last opening; it is the person's own data, read only by
/// them, cleared by them, erased with the account and gone after <see cref="ViewedHistory.Lifetime"/>.
/// </summary>
public sealed class ViewedPost
{
    public Guid AccountId { get; init; }

    public Guid PostId { get; init; }

    /// <summary>When the person last opened the post.</summary>
    public DateTimeOffset ViewedAt { get; init; }
}

/// <summary>
/// The history of opened posts (E08-10, ADR-0195): written when a signed-in person opens a post's page, read to leave
/// the opened posts out of the feeds of a person who turned «Скрывать просмотренные» on, and shown in «Просмотренные».
/// The history is kept apart from the view counter (ADR-0071, ADR-0083): clearing it changes no count.
/// </summary>
public sealed class ViewedHistory(
    PostsDbContext db, IEnumerable<IViewedPostsPreference> preferences, TimeProvider time)
{
    /// <summary>How long an opening is kept: older ones are erased by <see cref="ViewedHistoryPurgeService"/>.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(180);

    /// <summary>Keeps that <paramref name="account"/> opened <paramref name="postId"/> now; a repeat moves it up.</summary>
    public Task RecordAsync(Guid account, Guid postId, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        return db.Database.ExecuteSqlAsync(
            $"""
             INSERT INTO posts.viewed_posts (account_id, post_id, viewed_at) VALUES ({account}, {postId}, {now})
             ON CONFLICT (account_id, post_id) DO UPDATE SET viewed_at = EXCLUDED.viewed_at
             """,
            ct);
    }

    /// <summary>Erases the whole history of <paramref name="account"/>.</summary>
    public Task<int> ClearAsync(Guid account, CancellationToken ct) =>
        db.ViewedPosts.Where(v => v.AccountId == account).ExecuteDeleteAsync(ct);

    /// <summary>Erases the openings older than <see cref="Lifetime"/>; how many.</summary>
    public Task<int> PurgeAsync(CancellationToken ct)
    {
        var before = time.GetUtcNow() - Lifetime;
        return db.ViewedPosts.Where(v => v.ViewedAt < before).ExecuteDeleteAsync(ct);
    }

    /// <summary>
    /// <paramref name="page"/> without the cards of the posts the signed-in <paramref name="user"/> opened, when they
    /// turned «Скрывать просмотренные» on; a repost goes when its original was opened. The pinned post of the editorial
    /// staff goes too once opened. As with the reader's exclusions (ADR-0091) the cursor stays the whole page's, so a
    /// page may come shorter than asked, even empty with a next cursor.
    /// </summary>
    public async Task<CursorPage<FeedPostView>> HideViewedAsync(
        CursorPage<FeedPostView> page, ClaimsPrincipal user, CancellationToken ct)
    {
        if (page.Items.Count == 0 || PostEndpoints.AccountOf(user) is not { } reader || !await HidesAsync(reader, ct))
        {
            return page;
        }

        var ids = page.Items
            .SelectMany(i => i.Original is { } original ? [i.Post.Id, original.Post.Id] : new[] { i.Post.Id })
            .Distinct()
            .ToList();
        var viewed = (await db.ViewedPosts.AsNoTracking()
                .Where(v => v.AccountId == reader && ids.Contains(v.PostId))
                .Select(v => v.PostId)
                .ToListAsync(ct))
            .ToHashSet();
        return viewed.Count == 0
            ? page
            : new CursorPage<FeedPostView>(
                [
                    .. page.Items.Where(i => !viewed.Contains(i.Post.Id)
                        && (i.Original is not { } original || !viewed.Contains(original.Post.Id))),
                ],
                page.NextCursor);
    }

    /// <summary>Whether <paramref name="reader"/> turned «Скрывать просмотренные» on.</summary>
    public async Task<bool> HidesAsync(Guid reader, CancellationToken ct)
    {
        foreach (var preference in preferences)
        {
            if (await preference.HidesViewedAsync(reader, ct))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>
/// Erases the openings older than <see cref="ViewedHistory.Lifetime"/> once an hour (ADR-0195), so the history of a
/// person who stopped coming does not stay for ever. The statement is idempotent: instances running it at once only
/// repeat an empty delete.
/// </summary>
internal sealed partial class ViewedHistoryPurgeService(
    IServiceScopeFactory scopes, TimeProvider time, ILogger<ViewedHistoryPurgeService> log) : BackgroundService
{
    private static readonly TimeSpan _interval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_interval, time);
        try
        {
            // The first purge waits an interval, so a starting host touches nothing before it serves.
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<ViewedHistory>().PurgeAsync(stoppingToken);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    LogPurgeFailed(log, error);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The host is stopping; the next start purges again.
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Purging the old history of opened posts failed")]
    private static partial void LogPurgeFailed(ILogger logger, Exception error);
}
