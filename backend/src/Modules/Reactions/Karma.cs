using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Platform.Configuration;
using Platform.Modules.Comments.Contracts;
using Platform.Modules.Posts.Contracts;
using Platform.Modules.Reactions.Contracts;

namespace Platform.Modules.Reactions;

/// <summary>
/// The karma of an account as the last pass counted it (E10-06, ADR-0185): the sum of the ratings of its posts and
/// comments. An account with a karma of zero has no row.
/// </summary>
public sealed class AccountKarmaRow
{
    public Guid AccountId { get; init; }

    public int Value { get; set; }

    /// <summary>When the pass last wrote the value.</summary>
    public DateTimeOffset ComputedAt { get; set; }
}

/// <summary>The lowest karma each action asks for (ADR-0185); an action is allowed from its threshold up.</summary>
/// <param name="React">The threshold of putting a reaction.</param>
/// <param name="CreateTopic">The threshold of creating a topic.</param>
public sealed record KarmaThresholds(int React, int CreateTopic)
{
    /// <summary>
    /// Only a negative karma is refused (spec section 3). With the weights of today no rating is negative (ADR-0101),
    /// so the defaults refuse no one until a source of negative karma comes.
    /// </summary>
    public static KarmaThresholds Default { get; } = new(0, 0);

    /// <summary>The threshold of <paramref name="action"/>.</summary>
    public int Of(KarmaAction action) => action switch
    {
        KarmaAction.React => React,
        KarmaAction.CreateTopic => CreateTopic,
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, "An action without a karma threshold"),
    };

    /// <summary>Whether <paramref name="karma"/> reaches the threshold of <paramref name="action"/>.</summary>
    public bool Allows(KarmaAction action, int karma) => karma >= Of(action);
}

/// <summary>The settings of karma (ADR-0007, ADR-0185); each is described in docs/CONFIG.md.</summary>
public static class KarmaSettings
{
    /// <summary>Seconds between karma passes on an instance; 0 turns the passes off on it.</summary>
    public const string IntervalSecondsKey = "Reactions:Karma:IntervalSeconds";

    public const int DefaultIntervalSeconds = 60;

    /// <summary>The longest pause between passes the setting may ask for: an hour.</summary>
    public const int IntervalSecondsLimit = 3600;

    /// <summary>The lowest karma that may put a reaction.</summary>
    public const string ReactThresholdKey = "Reactions:Karma:Thresholds:React";

    /// <summary>The lowest karma that may create a topic.</summary>
    public const string CreateTopicThresholdKey = "Reactions:Karma:Thresholds:CreateTopic";

    /// <summary>The largest threshold either way.</summary>
    public const int ThresholdLimit = 1_000_000;

    public static IReadOnlyList<Setting> All { get; } =
    [
        new(IntervalSecondsKey, $"seconds between karma passes, 0 to {IntervalSecondsLimit}")
        {
            Default = DefaultIntervalSeconds.ToString(CultureInfo.InvariantCulture),
        },
        new(ReactThresholdKey, "the lowest karma that may put a reaction")
        {
            Default = KarmaThresholds.Default.React.ToString(CultureInfo.InvariantCulture),
        },
        new(CreateTopicThresholdKey, "the lowest karma that may create a topic")
        {
            Default = KarmaThresholds.Default.CreateTopic.ToString(CultureInfo.InvariantCulture),
        },
    ];

    /// <summary>
    /// The thresholds the configuration has now; an invalid value throws <see cref="InvalidOperationException"/>.
    /// </summary>
    public static KarmaThresholds ReadThresholds(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return new KarmaThresholds(
            ReadThreshold(configuration, ReactThresholdKey, KarmaThresholds.Default.React),
            ReadThreshold(configuration, CreateTopicThresholdKey, KarmaThresholds.Default.CreateTopic));
    }

    /// <summary>The pause between passes; <see cref="TimeSpan.Zero"/> when this instance does not count karma.</summary>
    public static TimeSpan ReadInterval(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var value = configuration[IntervalSecondsKey];
        if (string.IsNullOrWhiteSpace(value))
        {
            return TimeSpan.FromSeconds(DefaultIntervalSeconds);
        }

        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            && seconds <= IntervalSecondsLimit
                ? TimeSpan.FromSeconds(seconds)
                : throw new InvalidOperationException(
                    $"{IntervalSecondsKey}: '{value}' is not a whole number from 0 to {IntervalSecondsLimit}.");
    }

    private static int ReadThreshold(IConfiguration configuration, string key, int fallback)
    {
        var value = configuration[key];
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        return int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var threshold)
            && Math.Abs((long)threshold) <= ThresholdLimit
                ? threshold
                : throw new InvalidOperationException(
                    $"{key}: '{value}' is not a whole number from -{ThresholdLimit} to {ThresholdLimit}.");
    }
}

/// <summary><see cref="IAccountKarma"/> over the table of the karma pass and the thresholds of the settings.</summary>
internal sealed class AccountKarma(ReactionsDbContext db, IConfiguration configuration) : IAccountKarma
{
    public async Task<int> KarmaOfAsync(Guid accountId, CancellationToken cancellationToken) =>
        await db.Karma.AsNoTracking()
            .Where(k => k.AccountId == accountId)
            .Select(k => k.Value)
            .SingleOrDefaultAsync(cancellationToken);

    public async Task<bool> AllowsAsync(Guid accountId, KarmaAction action, CancellationToken cancellationToken) =>
        KarmaSettings.ReadThresholds(configuration).Allows(action, await KarmaOfAsync(accountId, cancellationToken));
}

/// <summary>What one karma pass did (ADR-0185).</summary>
/// <param name="Attributed">Ratings kept before karma whose author the pass found.</param>
/// <param name="Dropped">Ratings kept before karma whose target is gone for good, removed.</param>
/// <param name="Written">Accounts whose karma was written: new or changed.</param>
/// <param name="Removed">Accounts whose karma went back to zero, their rows removed.</param>
public sealed record KarmaPass(int Attributed, int Dropped, int Written, int Removed);

/// <summary>
/// One pass of the karma computation (E10-06, ADR-0185): it finds the authors of ratings kept before karma, sums the
/// ratings by author and writes the sums that changed. One instance at a time: a pass holds a transaction-level advisory
/// lock, and a pass that does not get it does nothing.
/// </summary>
public sealed class KarmaCalculator(
    ReactionsDbContext db, IPostDirectory posts, ICommentDirectory comments, TimeProvider time)
{
    /// <summary>The key of the advisory lock of the passes.</summary>
    public const long LockKey = 0x6b61726d61; // "karma"

    private const int _chunk = 500;

    /// <summary>Runs a pass; <c>null</c> when another instance is running one.</summary>
    public async Task<KarmaPass?> RunAsync(CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var locked = await db.Database
            .SqlQuery<bool>($"SELECT pg_try_advisory_xact_lock({LockKey}) AS \"Value\"")
            .SingleAsync(ct);
        if (!locked)
        {
            return null;
        }

        var (attributed, dropped) = await AttributeAsync(ct);
        var sums = await db.Ratings.AsNoTracking()
            .Where(r => r.AuthorAccountId != null)
            .GroupBy(r => r.AuthorAccountId!.Value)
            .Select(g => new { Account = g.Key, Value = g.Sum(r => r.Value) })
            .Where(g => g.Value != 0)
            .ToDictionaryAsync(g => g.Account, g => g.Value, ct);
        var stored = await db.Karma.ToDictionaryAsync(k => k.AccountId, ct);
        var now = time.GetUtcNow();
        var written = 0;
        foreach (var (account, value) in sums)
        {
            if (!stored.TryGetValue(account, out var row))
            {
                db.Karma.Add(new AccountKarmaRow { AccountId = account, Value = value, ComputedAt = now });
                written++;
            }
            else if (row.Value != value)
            {
                row.Value = value;
                row.ComputedAt = now;
                written++;
            }
        }

        var gone = stored.Values.Where(k => !sums.ContainsKey(k.AccountId)).ToList();
        db.Karma.RemoveRange(gone);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        db.ChangeTracker.Clear();
        return new KarmaPass(attributed, dropped, written, gone.Count);
    }

    // A rating kept before karma has no author: the modules of its target name them. A target gone for good can no
    // longer be shown or rated, so its rating is removed rather than asked about on every pass.
    private async Task<(int Attributed, int Dropped)> AttributeAsync(CancellationToken ct)
    {
        var attributed = 0;
        var dropped = 0;
        while (true)
        {
            var rows = await db.Ratings
                .Where(r => r.AuthorAccountId == null)
                .OrderBy(r => r.TargetKind).ThenBy(r => r.TargetId)
                .Take(_chunk)
                .ToListAsync(ct);
            if (rows.Count == 0)
            {
                return (attributed, dropped);
            }

            var postAuthors = await posts.AuthorsAsync(
                [.. rows.Where(r => r.TargetKind == ReactionTarget.Post).Select(r => r.TargetId)], ct);
            var commentAuthors = await comments.AuthorsAsync(
                [.. rows.Where(r => r.TargetKind == ReactionTarget.Comment).Select(r => r.TargetId)], ct);
            foreach (var row in rows)
            {
                var authors = row.TargetKind == ReactionTarget.Post ? postAuthors : commentAuthors;
                if (authors.TryGetValue(row.TargetId, out var author))
                {
                    row.AuthorAccountId = author;
                    attributed++;
                }
                else
                {
                    db.Ratings.Remove(row);
                    dropped++;
                }
            }

            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        }
    }
}

/// <summary>
/// Runs a karma pass every <c>Reactions:Karma:IntervalSeconds</c> (60 by default; 0 turns the passes off on this
/// instance), ADR-0185. Invalid settings stop the host at the start; a failed pass leaves the karma as it was, with an
/// error in the log.
/// </summary>
internal sealed partial class KarmaService(
    IServiceScopeFactory scopes, TimeProvider time, IConfiguration configuration, ILogger<KarmaService> log)
    : BackgroundService
{
    private readonly TimeSpan _interval = Validate(configuration);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_interval <= TimeSpan.Zero)
        {
            return;
        }

        using var timer = new PeriodicTimer(_interval, time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await RunAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The host is stopping; the next instance counts again from the ratings.
        }
    }

    private static TimeSpan Validate(IConfiguration configuration)
    {
        KarmaSettings.ReadThresholds(configuration);
        return KarmaSettings.ReadInterval(configuration);
    }

    private async Task RunAsync(CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<KarmaCalculator>().RunAsync(ct);
        }
        catch (Exception error) when (error is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            LogPassFailed(log, error);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The karma pass failed; the karma stays as it was")]
    private static partial void LogPassFailed(ILogger logger, Exception error);
}
