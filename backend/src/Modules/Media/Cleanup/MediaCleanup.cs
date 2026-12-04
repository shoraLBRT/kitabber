using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Platform.Modules.Media.Contracts;
using Platform.Modules.Media.ImageChecks;
using Platform.Modules.Media.Storage;

namespace Platform.Modules.Media.Cleanup;

/// <summary>The cleanup of unused files (E06-13, ADR-0193): how often, after how long, and whether it only reports.</summary>
/// <param name="Interval">Time between passes; zero turns the passes off on this instance.</param>
/// <param name="Retention">How old an unused file must be to be removed.</param>
/// <param name="DryRun">Whether a pass only reports what it would remove.</param>
public sealed record MediaCleanupSettings(TimeSpan Interval, TimeSpan Retention, bool DryRun)
{
    public const string IntervalHoursKey = "Media:Cleanup:IntervalHours";
    public const string RetentionDaysKey = "Media:Cleanup:RetentionDays";
    public const string DryRunKey = "Media:Cleanup:DryRun";
    public const int DefaultIntervalHours = 24;
    public const int DefaultRetentionDays = 30;
    public const int MaxIntervalHours = 24 * 7;
    public const int MaxRetentionDays = 3650;

    /// <summary>The settings; a value out of range stops the host.</summary>
    public static MediaCleanupSettings Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var hours = ReadWhole(configuration, IntervalHoursKey, DefaultIntervalHours, 0, MaxIntervalHours);
        var days = ReadWhole(configuration, RetentionDaysKey, DefaultRetentionDays, 1, MaxRetentionDays);
        var dry = configuration[DryRunKey];
        var dryRun = string.IsNullOrWhiteSpace(dry)
            ? false
            : bool.TryParse(dry, out var value) ? value : throw new InvalidOperationException($"{DryRunKey}: '{dry}' is not true or false.");
        return new MediaCleanupSettings(TimeSpan.FromHours(hours), TimeSpan.FromDays(days), dryRun);
    }

    private static int ReadWhole(IConfiguration configuration, string key, int fallback, int min, int max)
    {
        var value = configuration[key];
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number >= min && number <= max
            ? number
            : throw new InvalidOperationException($"{key}: '{value}' is not a whole number from {min} to {max}.");
    }
}

/// <summary>What one cleanup pass did (ADR-0193).</summary>
/// <param name="Checked">Files old enough that were checked for references.</param>
/// <param name="Removed">Of those, the unused files removed — or, in a dry run, that would have been.</param>
/// <param name="Bytes">The size of their originals.</param>
/// <param name="DryRun">Whether the pass only reported.</param>
public sealed record MediaCleanupPass(int Checked, int Removed, long Bytes, bool DryRun);

/// <summary>
/// One pass of the cleanup of unused files (E06-13, ADR-0193). A file is removed when it is older than the retention
/// and nothing names it: no link card of this module, and none of the modules behind <see cref="IMediaReferences"/>.
/// An image held for a moderator or rejected by one stays, for the moderator and the record. The original, the
/// transcoded video and the looping video go from the storage first, then the row; a file whose objects could not be
/// removed keeps its row and is tried again next time. One instance at a time: a pass holds a session-level
/// advisory lock, and a pass that does not get it does nothing.
/// </summary>
public sealed partial class MediaCleanup(
    MediaDbContext db,
    IObjectStorage storage,
    IEnumerable<IMediaReferences> references,
    MediaCleanupSettings settings,
    TimeProvider time,
    ILogger<MediaCleanup> logger)
{
    /// <summary>The key of the advisory lock of the passes.</summary>
    public const long LockKey = 0x6d656469616763; // "mediagc"

    private const int _chunk = 500;

    /// <summary>
    /// Runs a pass, a dry run when <paramref name="dryRun"/> or the settings say so; <c>null</c> when another
    /// instance is running one or no module reports its references.
    /// </summary>
    public async Task<MediaCleanupPass?> RunAsync(CancellationToken ct, bool dryRun = false)
    {
        dryRun |= settings.DryRun;
        var sources = references.ToList();
        if (sources.Count == 0)
        {
            // Without the modules that name files every file would look unused: a misassembled host removes nothing.
            LogNoSources(logger);
            return null;
        }

        // A session-level lock on a connection kept open for the pass: each file is removed in its own statement, so a
        // pass that fails half-way keeps what it removed.
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            var locked = await db.Database
                .SqlQuery<bool>($"SELECT pg_try_advisory_lock({LockKey}) AS \"Value\"")
                .SingleAsync(ct);
            if (!locked)
            {
                return null;
            }

            try
            {
                return await PassAsync(sources, dryRun, ct);
            }
            finally
            {
                await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_unlock({LockKey})", CancellationToken.None);
            }
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    private async Task<MediaCleanupPass> PassAsync(List<IMediaReferences> sources, bool dryRun, CancellationToken ct)
    {
        var before = time.GetUtcNow() - settings.Retention;
        var (checkedCount, removed, bytes) = (0, 0, 0L);
        (DateTimeOffset At, Guid Id)? after = null;
        while (true)
        {
            var candidates = db.Files.AsNoTracking().Where(f =>
                f.CreatedAt < before && f.ImageCheck != ImageCheckStatus.Held && f.ImageCheck != ImageCheckStatus.Rejected);
            if (after is { } last)
            {
                candidates = candidates.Where(f => EF.Functions.GreaterThan(
                    ValueTuple.Create(f.CreatedAt, f.Id), ValueTuple.Create(last.At, last.Id)));
            }

            var files = await candidates.OrderBy(f => f.CreatedAt).ThenBy(f => f.Id).Take(_chunk)
                .Select(f => new { f.Id, f.CreatedAt, f.StorageKey, f.Size })
                .ToListAsync(ct);
            if (files.Count == 0)
            {
                break;
            }

            after = (files[^1].CreatedAt, files[^1].Id);
            checkedCount += files.Count;
            var used = await ReferencedAsync([.. files.Select(f => f.Id)], sources, ct);
            foreach (var file in files.Where(f => !used.Contains(f.Id)))
            {
                if (dryRun)
                {
                    LogWouldRemove(logger, file.Id, file.Size);
                }
                else if (!await RemoveAsync(file.Id, file.StorageKey, ct))
                {
                    continue;
                }

                removed++;
                bytes += file.Size;
            }

            if (files.Count < _chunk)
            {
                break;
            }
        }

        var pass = new MediaCleanupPass(checkedCount, removed, bytes, dryRun);
        LogPass(logger, pass.DryRun, pass.Checked, pass.Removed, pass.Bytes);
        return pass;
    }

    private async Task<HashSet<Guid>> ReferencedAsync(
        List<Guid> ids, List<IMediaReferences> sources, CancellationToken ct)
    {
        var used = (await db.LinkCards.AsNoTracking()
            .Where(c => c.ImageMediaId != null && ids.Contains(c.ImageMediaId.Value))
            .Select(c => c.ImageMediaId!.Value)
            .ToListAsync(ct)).ToHashSet();
        foreach (var source in sources)
        {
            var rest = ids.Where(id => !used.Contains(id)).ToList();
            if (rest.Count == 0)
            {
                break;
            }

            used.UnionWith(await source.FindReferencedAsync(rest, ct));
        }

        return used;
    }

    // The objects first: a row left without its objects would be served as missing, an object left without its row
    // would never be found again.
    private async Task<bool> RemoveAsync(Guid id, string storageKey, CancellationToken ct)
    {
        var folders = await db.Videos.AsNoTracking().Where(v => v.FileId == id && v.OutputKey != null).Select(v => v.OutputKey!)
            .Concat(db.Loops.AsNoTracking().Where(l => l.FileId == id && l.OutputKey != null).Select(l => l.OutputKey!))
            .ToListAsync(ct);
        try
        {
            await storage.DeleteAsync(storageKey, ct);
            foreach (var folder in folders)
            {
                await storage.DeleteFolderAsync(folder, ct);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            LogNotRemoved(logger, e, id);
            return false;
        }

        // The video and the loop rows go with the file (ON DELETE CASCADE).
        await db.Files.Where(f => f.Id == id).ExecuteDeleteAsync(ct);
        return true;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "No module reports the files it names; the cleanup of unused files is skipped")]
    private static partial void LogNoSources(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Dry run: the unused file {MediaId} ({Size} bytes) would be removed")]
    private static partial void LogWouldRemove(ILogger logger, Guid mediaId, long size);

    [LoggerMessage(Level = LogLevel.Error, Message = "The objects of the unused file {MediaId} could not be removed; it is tried again next time")]
    private static partial void LogNotRemoved(ILogger logger, Exception exception, Guid mediaId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Cleanup of unused files (dry run: {DryRun}): {Checked} checked, {Removed} removed, {Bytes} bytes")]
    private static partial void LogPass(ILogger logger, bool dryRun, int @checked, int removed, long bytes);
}

/// <summary>
/// Runs a cleanup pass every <c>Media:Cleanup:IntervalHours</c> (24 by default; 0 turns the passes off on this
/// instance) in the workers host, ADR-0193. A failed pass is logged; the next one starts over.
/// </summary>
internal sealed partial class MediaCleanupService(
    IServiceScopeFactory scopes, TimeProvider time, MediaCleanupSettings settings, ILogger<MediaCleanupService> log)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (settings.Interval <= TimeSpan.Zero)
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
            // The host is stopping; the next instance starts over.
        }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<MediaCleanup>().RunAsync(ct);
        }
        catch (Exception error) when (error is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            LogPassFailed(log, error);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The cleanup of unused files failed; the files stay as they were")]
    private static partial void LogPassFailed(ILogger logger, Exception error);
}
