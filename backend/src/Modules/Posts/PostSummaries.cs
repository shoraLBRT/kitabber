using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Platform.Messaging;
using Platform.Modules.Moderation.Contracts;
using Platform.Modules.Posts.Contracts;

namespace Platform.Modules.Posts;

/// <summary>
/// The author turned the summary of their post back on (E17-11, ADR-0271): the workers look at the post again. Internal
/// to the module, published through its outbox.
/// </summary>
public sealed record PostSummaryRequested(Guid PostId);

/// <summary>
/// The automatic summaries in the workers (E17-11, ADR-0271). An event about a post asks for a summary of its current
/// text — once per text — or drops it when the post is too short or no longer public; a pass then sends the asked texts
/// to the provider, one at a time, with a timeout, retries and an hourly budget. Publishing never waits for any of it.
/// </summary>
public sealed partial class PostSummaries(
    PostsDbContext db,
    IHeldContent held,
    ISummaryProvider provider,
    PostSummarySettings settings,
    TimeProvider time,
    ILogger<PostSummaries> log)
{
    /// <summary>The longest pass: the rest waits for the next one.</summary>
    public const int BatchSize = 20;

    /// <summary>
    /// Looks at the post's current text after an event; the change is saved with the consumer's inbox record. A repeated
    /// event for the same text changes nothing.
    /// </summary>
    public async Task RequestAsync(Guid postId, CancellationToken ct)
    {
        if (settings.Provider == SummaryProviderKind.None)
        {
            return;
        }

        var now = time.GetUtcNow();
        var post = await db.Posts.AsNoTracking().IgnoreQueryFilters().SingleOrDefaultAsync(p => p.Id == postId, ct);
        var row = await db.PostSummaries.SingleOrDefaultAsync(s => s.PostId == postId, ct);
        if (post is null)
        {
            return;
        }

        var source = PostSummaryRules.SourceOf(post);
        if (!PostSummaryRules.IsEligible(post, source, settings.MinLength))
        {
            row?.Clear(now);
            return;
        }

        if (row is null)
        {
            row = AutoSummary.For(postId, now);
            db.PostSummaries.Add(row);
        }

        if (row.Enabled)
        {
            row.Request(PostSummaryRules.HashOf(source), now);
        }
    }

    /// <summary>
    /// One pass: the asked summaries that are due, within the hourly budget, each saved as soon as it is done. Returns how
    /// many were attempted.
    /// </summary>
    public async Task<int> GenerateDueAsync(CancellationToken ct)
    {
        if (settings.Provider == SummaryProviderKind.None)
        {
            return 0;
        }

        var now = time.GetUtcNow();
        var started = await db.PostSummaries.CountAsync(s => s.LastAttemptAt > now.AddHours(-1), ct);
        var room = Math.Min(BatchSize, PostSummaryRules.Room(settings.HourlyLimit, started));
        if (room == 0)
        {
            return 0;
        }

        var due = await db.PostSummaries
            .Where(s => s.Enabled && s.Status == PostSummaryStatus.Pending && s.DueAt <= now)
            .OrderBy(s => s.DueAt)
            .Select(s => s.PostId)
            .Take(room)
            .ToListAsync(ct);
        var attempted = 0;
        foreach (var postId in due)
        {
            if (await GenerateAsync(postId, ct))
            {
                attempted++;
            }
        }

        return attempted;
    }

    private async Task<bool> GenerateAsync(Guid postId, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var now = time.GetUtcNow();
        var row = await db.PostSummaries.SingleOrDefaultAsync(s => s.PostId == postId, ct);
        var post = await db.Posts.AsNoTracking().SingleOrDefaultAsync(p => p.Id == postId, ct);
        if (row is not { Enabled: true, Status: PostSummaryStatus.Pending } || row.DueAt > now)
        {
            return false;
        }

        var source = post is null ? string.Empty : PostSummaryRules.SourceOf(post);
        if (post is null || !PostSummaryRules.IsEligible(post, source, settings.MinLength))
        {
            row.Clear(now);
            await SaveAsync(ct);
            return false;
        }

        // Not public yet (ADR-0188): nothing leaves until a moderator lets the post through.
        if (await held.PostHoldAsync(post.Id, ct) == PostHold.Premoderated)
        {
            row.Postpone(now + PostSummaryRules.HeldDelay, now);
            await SaveAsync(ct);
            return false;
        }

        var hash = PostSummaryRules.HashOf(source);
        if (hash != row.SourceHash)
        {
            // Edited since it was asked: the edit's own event asks for the new text.
            row.Request(hash, now);
            await SaveAsync(ct);
            return false;
        }

        row.Claim(now, settings.Timeout * 2);
        if (!await SaveAsync(ct))
        {
            return false;
        }

        string? text;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(settings.Timeout);
            text = PostSummaryRules.Clean(await provider.SummarizeAsync(source, timeout.Token));
        }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            LogProviderFailed(log, error, postId, row.Attempts);
            text = null;
        }

        var finished = time.GetUtcNow();
        if (text is null)
        {
            row.Fail(finished);
        }
        else
        {
            row.Complete(hash, text, provider.Name, finished);
        }

        await SaveAsync(ct);
        return true;
    }

    // An event changed the row meanwhile: its change stands, and the pass takes the row again when it is due.
    private async Task<bool> SaveAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The summary of post {PostId} failed, attempt {Attempt}")]
    private static partial void LogProviderFailed(ILogger logger, Exception error, Guid postId, int attempt);
}

/// <summary>The events that ask for a summary: a post changed (ADR-0094) or its author turned the summary on.</summary>
public sealed class PostSummaryConsumer(PostSummaries summaries)
    : IConsumer<PostChanged>, IConsumer<PostSummaryRequested>
{
    public Task Consume(ConsumeContext<PostChanged> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return summaries.RequestAsync(context.Message.PostId, context.CancellationToken);
    }

    public Task Consume(ConsumeContext<PostSummaryRequested> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return summaries.RequestAsync(context.Message.PostId, context.CancellationToken);
    }
}

/// <summary>The inbox of the Posts schema for <see cref="PostSummaryConsumer"/> (ADR-0005).</summary>
public sealed class PostSummaryConsumerDefinition : ModuleConsumerDefinition<PostSummaryConsumer, PostsDbContext>;

/// <summary>
/// Runs a pass of the automatic summaries every <c>Posts:Summaries:IntervalSeconds</c> (30 by default; 0 turns the
/// passes off on this instance), ADR-0271. A failed pass is logged; the asked summaries wait for the next one.
/// </summary>
internal sealed partial class PostSummaryService(
    IServiceScopeFactory scopes, TimeProvider time, PostSummarySettings settings, ILogger<PostSummaryService> log)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (settings.Interval <= TimeSpan.Zero || settings.Provider == SummaryProviderKind.None)
        {
            return;
        }

        using var timer = new PeriodicTimer(settings.Interval, time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await RunAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The host is stopping; the leases run out and the next instance takes the rows.
        }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<PostSummaries>().GenerateDueAsync(ct);
        }
        catch (Exception error) when (error is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            LogPassFailed(log, error);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The pass of the post summaries failed; the asked ones wait for the next")]
    private static partial void LogPassFailed(ILogger logger, Exception error);
}
