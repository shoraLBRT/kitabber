using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Npgsql;

namespace Platform.Modules.Moderation;

/// <summary>The lists as a check reads them: the normalized values of each list and the action of each list.</summary>
/// <param name="Entries">The normalized values, by list.</param>
/// <param name="Actions">The action of each list (<see cref="SpamActions"/>).</param>
public sealed record SpamListSnapshot(
    IReadOnlyDictionary<string, string[]> Entries,
    IReadOnlyDictionary<string, string> Actions)
{
    public IReadOnlyList<string> Of(string list) => Entries.TryGetValue(list, out var values) ? values : [];

    public string ActionOf(string list) =>
        Actions.TryGetValue(list, out var action) ? action : SpamLists.DefaultAction(list);
}

/// <summary>How adding an entry ended.</summary>
public enum SpamEntryOutcome
{
    Done,
    Invalid,
    AlreadyListed,
}

/// <summary>
/// The lists of the antispam (E15-08, ADR-0172) in the schema <c>moderation</c>, edited in the admin panel. A check
/// reads them from the cache (<see cref="IDistributedCache"/>, Redis on the stands) under one key, and every change
/// drops that key: the next check reads the database once and caches the lists again.
/// </summary>
public sealed class AntispamLists(ModerationDbContext db, IDistributedCache cache, TimeProvider time)
{
    /// <summary>The key of the cached lists.</summary>
    public const string CacheKey = "moderation:antispam:lists";

    /// <summary>
    /// How long the cached lists live at most: a change drops them at once, this only bounds a drop that did not reach
    /// the cache.
    /// </summary>
    public static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(10);

    /// <summary>The lists for a check, from the cache when it has them.</summary>
    public async Task<SpamListSnapshot> SnapshotAsync(CancellationToken ct)
    {
        if (await cache.GetAsync(CacheKey, ct) is { } cached
            && JsonSerializer.Deserialize<SpamListSnapshot>(cached) is { } snapshot)
        {
            return snapshot;
        }

        var entries = await db.SpamListEntries.AsNoTracking().Select(e => new { e.List, e.Normalized }).ToListAsync(ct);
        var actions = await db.SpamListSettings.AsNoTracking().ToDictionaryAsync(s => s.List, s => s.Action, ct);
        var read = new SpamListSnapshot(
            entries.GroupBy(e => e.List).ToDictionary(g => g.Key, g => g.Select(e => e.Normalized).ToArray()),
            actions);
        await cache.SetAsync(
            CacheKey,
            JsonSerializer.SerializeToUtf8Bytes(read),
            new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = CacheFor },
            ct);
        return read;
    }

    /// <summary>The entries of every list, newest first.</summary>
    public async Task<IReadOnlyList<SpamListEntry>> EntriesAsync(CancellationToken ct) =>
        await db.SpamListEntries.AsNoTracking().OrderByDescending(e => e.AddedAt).ThenByDescending(e => e.Id)
            .ToListAsync(ct);

    /// <summary>
    /// The action of every list, the default one for a list never changed; <c>null</c> for the exceptions, which have
    /// none.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, string?>> ActionsAsync(CancellationToken ct)
    {
        var chosen = await db.SpamListSettings.AsNoTracking().ToDictionaryAsync(s => s.List, s => s.Action, ct);
        return SpamLists.All.ToDictionary(
            l => l,
            l => SpamLists.HasAction(l) ? chosen.GetValueOrDefault(l) ?? SpamLists.DefaultAction(l) : null);
    }

    /// <summary>Adds <paramref name="value"/> to <paramref name="list"/>, unless it is no entry or is listed already.</summary>
    public async Task<(SpamEntryOutcome Outcome, SpamListEntry? Entry)> AddAsync(
        string list, string value, Guid admin, CancellationToken ct)
    {
        var trimmed = value.Trim();
        if (trimmed.Length is 0 or > SpamText.EntryMaxLength || SpamText.NormalizeEntry(list, trimmed) is not { } normalized)
        {
            return (SpamEntryOutcome.Invalid, null);
        }

        if (await db.SpamListEntries.AnyAsync(e => e.List == list && e.Normalized == normalized, ct))
        {
            return (SpamEntryOutcome.AlreadyListed, null);
        }

        var entry = SpamListEntry.Add(list, trimmed, normalized, admin, time.GetUtcNow());
        db.SpamListEntries.Add(entry);
        // The edit and its line of the journal are one change (ADR-0179).
        db.Journal.Add(JournalEntry.OfSpamList(
            JournalEntry.SpamListEntryKind, JournalAction.Applied, list, entry.Value, entry.Id, admin, entry.AddedAt));
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
        })
        {
            return (SpamEntryOutcome.AlreadyListed, null);
        }

        await cache.RemoveAsync(CacheKey, ct);
        return (SpamEntryOutcome.Done, entry);
    }

    /// <summary>Removes the entry <paramref name="id"/> of <paramref name="list"/>; <c>false</c> when there is none.</summary>
    public async Task<bool> RemoveAsync(string list, Guid id, Guid admin, CancellationToken ct)
    {
        if (await db.SpamListEntries.SingleOrDefaultAsync(e => e.Id == id && e.List == list, ct) is not { } entry)
        {
            return false;
        }

        db.SpamListEntries.Remove(entry);
        db.Journal.Add(JournalEntry.OfSpamList(
            JournalEntry.SpamListEntryKind, JournalAction.Lifted, list, entry.Value, entry.Id, admin, time.GetUtcNow()));
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Another admin removed it at the same moment; their line is the one kept.
            return false;
        }

        await cache.RemoveAsync(CacheKey, ct);
        return true;
    }

    /// <summary>Sets the action of <paramref name="list"/>.</summary>
    public async Task SetActionAsync(string list, string action, Guid admin, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        db.Journal.Add(JournalEntry.OfSpamList(
            JournalEntry.SpamListActionKind, JournalAction.Applied, list, action, null, admin, now));
        if (await db.SpamListSettings.SingleOrDefaultAsync(s => s.List == list, ct) is { } setting)
        {
            setting.Change(action, admin, now);
        }
        else
        {
            db.SpamListSettings.Add(SpamListSetting.Of(list, action, admin, now));
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
        })
        {
            // Another admin set it at the same moment; the last one written is the one kept.
            db.ChangeTracker.Clear();
            var row = await db.SpamListSettings.SingleAsync(s => s.List == list, ct);
            row.Change(action, admin, now);
            db.Journal.Add(JournalEntry.OfSpamList(
                JournalEntry.SpamListActionKind, JournalAction.Applied, list, action, null, admin, now));
            await db.SaveChangesAsync(ct);
        }

        await cache.RemoveAsync(CacheKey, ct);
    }
}
