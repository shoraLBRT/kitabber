using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Platform.Messaging;
using Platform.Modules.Media.Contracts;
using Platform.Modules.Moderation.Contracts;
using Platform.Modules.Posts.Contracts;

namespace Platform.Modules.Posts;

/// <summary>
/// The author turned the reading of their post off or on (E17-12, ADR-0272): the workers drop the file or look at the
/// post again. Internal to the module, published through its outbox.
/// </summary>
public sealed record PostAudioRequested(Guid PostId);

/// <summary>
/// The readings of posts aloud in the workers (E17-12, ADR-0272). An event about a post asks for a reading of its
/// current text — once per text — or drops the file when the post is too short or too long, no longer public, or the
/// author turned the reading off; a pass then sends the asked texts to the provider, one at a time, with a timeout,
/// retries and an hourly budget, and keeps each answer in the media storage. Publishing never waits for any of it.
/// </summary>
public sealed partial class PostAudios(
    PostsDbContext db,
    IHeldContent held,
    ISpeechProvider provider,
    IGeneratedAudio files,
    PostAudioSettings settings,
    TimeProvider time,
    ILogger<PostAudios> log)
{
    /// <summary>The longest pass: the rest waits for the next one.</summary>
    public const int BatchSize = 10;

    /// <summary>
    /// Looks at the post's current text after an event; the change is saved with the consumer's inbox record, a dropped
    /// file is removed at once. A repeated event for the same text changes nothing. With no provider nothing is asked,
    /// but the files of posts that stopped being public still go.
    /// </summary>
    public async Task RequestAsync(Guid postId, CancellationToken ct)
    {
        var row = await db.PostAudios.SingleOrDefaultAsync(a => a.PostId == postId, ct);
        if (row is null && settings.Provider == SpeechProviderKind.None)
        {
            return;
        }

        var now = time.GetUtcNow();
        var post = await db.Posts.AsNoTracking().IgnoreQueryFilters().SingleOrDefaultAsync(p => p.Id == postId, ct);
        var source = post is null ? string.Empty : PostAudioRules.SourceOf(post);
        if (post is null
            || row is { Enabled: false }
            || !PostAudioRules.IsEligible(post, source, settings.MinLength, settings.MaxLength))
        {
            await DropAsync(row?.Clear(now), ct);
            return;
        }

        if (settings.Provider == SpeechProviderKind.None)
        {
            return;
        }

        if (row is null)
        {
            row = PostAudio.For(postId, now);
            db.PostAudios.Add(row);
        }

        await DropAsync(row.Request(PostAudioRules.HashOf(source), now), ct);
    }

    /// <summary>
    /// One pass: the asked readings that are due, within the hourly budget, each saved as soon as it is done. Returns how
    /// many were attempted.
    /// </summary>
    public async Task<int> GenerateDueAsync(CancellationToken ct)
    {
        if (settings.Provider == SpeechProviderKind.None)
        {
            return 0;
        }

        var now = time.GetUtcNow();
        var started = await db.PostAudios.CountAsync(a => a.LastAttemptAt > now.AddHours(-1), ct);
        var room = Math.Min(BatchSize, PostAudioRules.Room(settings.HourlyLimit, started));
        if (room == 0)
        {
            return 0;
        }

        var due = await db.PostAudios
            .Where(a => a.Enabled && a.Status == PostAudioStatus.Pending && a.DueAt <= now)
            .OrderBy(a => a.DueAt)
            .Select(a => a.PostId)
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
        var row = await db.PostAudios.SingleOrDefaultAsync(a => a.PostId == postId, ct);
        var post = await db.Posts.AsNoTracking().SingleOrDefaultAsync(p => p.Id == postId, ct);
        if (row is not { Enabled: true, Status: PostAudioStatus.Pending } || row.DueAt > now)
        {
            return false;
        }

        var source = post is null ? string.Empty : PostAudioRules.SourceOf(post);
        if (post is null || !PostAudioRules.IsEligible(post, source, settings.MinLength, settings.MaxLength))
        {
            var dropped = row.Clear(now);
            if (await SaveAsync(ct))
            {
                await DropAsync(dropped, ct);
            }

            return false;
        }

        // Not public yet (ADR-0188): nothing leaves until a moderator lets the post through.
        if (await held.PostHoldAsync(post.Id, ct) == PostHold.Premoderated)
        {
            row.Postpone(now + PostAudioRules.HeldDelay, now);
            await SaveAsync(ct);
            return false;
        }

        var hash = PostAudioRules.HashOf(source);
        if (hash != row.SourceHash)
        {
            // Edited since it was asked: the edit's own event asks for the new text.
            var dropped = row.Request(hash, now);
            if (await SaveAsync(ct))
            {
                await DropAsync(dropped, ct);
            }

            return false;
        }

        row.Claim(now, settings.Timeout * 2);
        if (!await SaveAsync(ct))
        {
            return false;
        }

        Guid? media = null;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(settings.Timeout);
            var audio = await provider.SynthesizeAsync(source, settings.Voice, timeout.Token);
            var stored = await files.StoreAsync(post.AuthorAccountId, audio.Content, ct);
            if (stored.File is { } file)
            {
                media = file.Id;
            }
            else
            {
                LogRefused(log, postId, stored.Refusal);
            }
        }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            LogProviderFailed(log, error, postId, row.Attempts);
        }

        var finished = time.GetUtcNow();
        if (media is not { } made)
        {
            row.Fail(finished);
            await SaveAsync(ct);
            return true;
        }

        // An event changed the row meanwhile (an edit, the switch): the new file is not wanted.
        if (!row.Complete(hash, made, provider.Name, settings.Voice, finished) || !await SaveAsync(ct))
        {
            await DropAsync(made, ct);
        }

        return true;
    }

    private async Task DropAsync(Guid? media, CancellationToken ct)
    {
        if (media is { } id)
        {
            await files.DeleteAsync(id, ct);
        }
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "The reading of post {PostId} failed, attempt {Attempt}")]
    private static partial void LogProviderFailed(ILogger logger, Exception error, Guid postId, int attempt);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The reading of post {PostId} was not stored: {Refusal}")]
    private static partial void LogRefused(ILogger logger, Guid postId, GeneratedAudioRefusal? refusal);
}

/// <summary>The events that ask for a reading: a post changed (ADR-0094) or its author switched the reading.</summary>
public sealed class PostAudioConsumer(PostAudios audios)
    : IConsumer<PostChanged>, IConsumer<PostAudioRequested>
{
    public Task Consume(ConsumeContext<PostChanged> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return audios.RequestAsync(context.Message.PostId, context.CancellationToken);
    }

    public Task Consume(ConsumeContext<PostAudioRequested> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return audios.RequestAsync(context.Message.PostId, context.CancellationToken);
    }
}

/// <summary>The inbox of the Posts schema for <see cref="PostAudioConsumer"/> (ADR-0005).</summary>
public sealed class PostAudioConsumerDefinition : ModuleConsumerDefinition<PostAudioConsumer, PostsDbContext>;

/// <summary>
/// Runs a pass of the readings every <c>Posts:Audio:IntervalSeconds</c> (30 by default; 0 turns the passes off on this
/// instance), ADR-0272. A failed pass is logged; the asked readings wait for the next one.
/// </summary>
internal sealed partial class PostAudioService(
    IServiceScopeFactory scopes, TimeProvider time, PostAudioSettings settings, ILogger<PostAudioService> log)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (settings.Interval <= TimeSpan.Zero || settings.Provider == SpeechProviderKind.None)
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
            await scope.ServiceProvider.GetRequiredService<PostAudios>().GenerateDueAsync(ct);
        }
        catch (Exception error) when (error is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            LogPassFailed(log, error);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The pass of the post readings failed; the asked ones wait for the next")]
    private static partial void LogPassFailed(ILogger logger, Exception error);
}
