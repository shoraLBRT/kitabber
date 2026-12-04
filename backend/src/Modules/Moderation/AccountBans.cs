using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Npgsql;
using Platform.Http;
using Platform.Messaging;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Moderation.Contracts;

namespace Platform.Modules.Moderation;

/// <summary>How putting or lifting a ban ended.</summary>
public enum BanOutcome
{
    Done,
    AccountNotFound,
    Outranked,
    AlreadyChanged,
    NotApplied,
}

/// <summary>
/// The bans of accounts (E15-05, ADR-0171). Putting one replaces the ban of the same kind the account had (lifted or
/// past its term or not), writes the journal line and the event that tells the account in one transaction of the schema
/// <c>moderation</c>, and drops the cached bans of the account. Only an account of a lower rank is banned: a moderator
/// does not ban a moderator or an admin, nor themself.
/// </summary>
public sealed class AccountBans(
    ModerationDbContext db,
    IModuleOutbox<ModerationDbContext> outbox,
    IAccountRanks ranks,
    IDistributedCache cache,
    TimeProvider time)
{
    /// <summary>The bans that hold on the account now, oldest first.</summary>
    public async Task<IReadOnlyList<Ban>> HoldingAsync(Guid accountId, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var bans = await db.Bans.AsNoTracking()
            .Where(b => b.AccountId == accountId && b.LiftedAt == null && (b.Until == null || b.Until > now))
            .OrderBy(b => b.AppliedAt)
            .ToListAsync(ct);
        return bans;
    }

    /// <summary>The kinds of the bans that hold now on each of <paramref name="accountIds"/>, for a page of the panel.</summary>
    public async Task<ILookup<Guid, string>> HoldingKindsAsync(IReadOnlyCollection<Guid> accountIds, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var bans = await db.Bans.AsNoTracking()
            .Where(b => accountIds.Contains(b.AccountId) && b.LiftedAt == null && (b.Until == null || b.Until > now))
            .Select(b => new { b.AccountId, b.Kind })
            .ToListAsync(ct);
        return bans.ToLookup(b => b.AccountId, b => b.Kind);
    }

    /// <summary>Bans the account with <paramref name="kind"/> until <paramref name="until"/> (for good when <c>null</c>).</summary>
    public async Task<(BanOutcome Outcome, Ban? Ban)> PutAsync(
        Guid accountId, string kind, DateTimeOffset? until, string reason, string? note, Guid moderator,
        CancellationToken ct)
    {
        if (await OutrankedAsync(accountId, moderator, ct) is { } refused)
        {
            return (refused, null);
        }

        var now = time.GetUtcNow();
        var ban = Ban.Put(accountId, kind, until, reason, note, moderator, now);
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            foreach (var old in await db.Bans.Where(b => b.AccountId == accountId && b.Kind == kind && b.LiftedAt == null)
                         .ToListAsync(ct))
            {
                // Replaced by the new ban, whose journal line says what holds now.
                old.Lift(moderator, now);
            }

            // The replaced row is lifted before the new one comes, or the unique index would refuse it.
            await db.SaveChangesAsync(ct);
            db.Bans.Add(ban);
            db.Journal.Add(JournalEntry.Of(ban, JournalAction.Applied, moderator, now));
            await outbox.Publish(
                new AccountRestricted(ban.Id, accountId, kind, until, TitleOf(reason), note, now, RuleOf(reason)), ct);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException e) when (e.InnerException is PostgresException
            {
                SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: ModerationDbContext.BanIndex,
            })
            {
                return (BanOutcome.AlreadyChanged, null);
            }

            await transaction.CommitAsync(ct);
        }

        await AccountRestrictions.ForgetAsync(cache, accountId, ct);
        return (BanOutcome.Done, ban);
    }

    /// <summary>
    /// Lifts the ban <paramref name="kind"/> that holds on the account before its term; <paramref name="notify"/>
    /// <c>false</c> leaves the account's notification to the caller (an appeal overturned, ADR-0192).
    /// </summary>
    public async Task<BanOutcome> LiftAsync(
        Guid accountId, string kind, Guid moderator, CancellationToken ct, bool notify = true)
    {
        if (await OutrankedAsync(accountId, moderator, ct) is { } refused)
        {
            return refused;
        }

        var now = time.GetUtcNow();
        var ban = await db.Bans.SingleOrDefaultAsync(b => b.AccountId == accountId && b.Kind == kind && b.LiftedAt == null, ct);
        if (ban is null || !ban.HoldsAt(now))
        {
            return BanOutcome.NotApplied;
        }

        ban.Lift(moderator, now);
        db.Journal.Add(JournalEntry.Of(ban, JournalAction.Lifted, moderator, now));
        if (notify)
        {
            await outbox.Publish(new AccountRestrictionLifted(ban.Id, accountId, kind, now), ct);
        }

        await db.SaveChangesAsync(ct);
        await AccountRestrictions.ForgetAsync(cache, accountId, ct);
        return BanOutcome.Done;
    }

    private static string TitleOf(string reason) => SanctionReasons.Find(reason)?.Title ?? reason;

    private static string? RuleOf(string reason) => SanctionReasons.Find(reason)?.Rule;

    // Only an account below the moderator on the ladder is banned or unbanned by them.
    private async Task<BanOutcome?> OutrankedAsync(Guid accountId, Guid moderator, CancellationToken ct)
    {
        if (await ranks.RankAsync(accountId, ct) is not { } target)
        {
            return BanOutcome.AccountNotFound;
        }

        var own = await ranks.RankAsync(moderator, ct) ?? Roles.RankOf(Roles.User);
        return target >= own ? BanOutcome.Outranked : null;
    }
}

/// <summary>
/// <see cref="IAccountRestrictions"/> from the bans (E15-05, ADR-0171). The bans of an account that are not lifted are
/// cached for <see cref="CacheFor"/> — a write request reads one cache key, not the database — and the cache is dropped
/// when a ban is put or lifted. A term is compared with the clock on every check, so a ban ends on time even from the
/// cache.
/// </summary>
internal sealed class AccountRestrictions(ModerationDbContext db, IDistributedCache cache, TimeProvider time)
    : IAccountRestrictions
{
    /// <summary>How long the bans of an account stay cached.</summary>
    public static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(1);

    public async Task<IReadOnlyList<AccountRestriction>> HoldingAsync(Guid accountId, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        return [.. (await NotLiftedAsync(accountId, cancellationToken)).Where(r => r.Until is null || r.Until > now)];
    }

    public async Task<AccountRestriction?> ContentBlockedAsync(Guid accountId, CancellationToken cancellationToken) =>
        (await HoldingAsync(accountId, cancellationToken)).FirstOrDefault(r => r.Kind == RestrictionKinds.General);

    public async Task<AccountRestriction?> MessagesBlockedAsync(Guid accountId, CancellationToken cancellationToken)
    {
        var holding = await HoldingAsync(accountId, cancellationToken);
        return holding.FirstOrDefault(r => r.Kind == RestrictionKinds.General)
            ?? holding.FirstOrDefault(r => r.Kind == RestrictionKinds.Messages);
    }

    internal static Task ForgetAsync(IDistributedCache cache, Guid accountId, CancellationToken ct) =>
        cache.RemoveAsync(KeyOf(accountId), ct);

    private static string KeyOf(Guid accountId) => $"moderation:bans:{accountId:N}";

    private async Task<IReadOnlyList<AccountRestriction>> NotLiftedAsync(Guid accountId, CancellationToken ct)
    {
        var key = KeyOf(accountId);
        if (await cache.GetAsync(key, ct) is { } cached)
        {
            return JsonSerializer.Deserialize<List<AccountRestriction>>(cached) ?? [];
        }

        var bans = await db.Bans.AsNoTracking()
            .Where(b => b.AccountId == accountId && b.LiftedAt == null)
            .OrderBy(b => b.AppliedAt)
            .ToListAsync(ct);
        List<AccountRestriction> restrictions =
        [
            .. bans.Select(b => new AccountRestriction(
                b.Kind, b.Until, b.Reason, SanctionReasons.Find(b.Reason)?.Title ?? b.Reason, b.Note)),
        ];
        await cache.SetAsync(
            key,
            JsonSerializer.SerializeToUtf8Bytes(restrictions),
            new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = CacheFor },
            ct);
        return restrictions;
    }
}

/// <summary>
/// Refuses a banned account the endpoints marked by <see cref="AccountWrites.RequiresUnrestrictedAccount"/> (E15-05,
/// ADR-0171): <c>403</c> with the code <see cref="AccountWrites.RestrictedCode"/>, the kind, the term and the reason. It
/// runs after authorization, so only a signed-in account reaches the check, and an unmarked endpoint costs nothing.
/// </summary>
internal sealed class AccountRestrictionMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, IAccountRestrictions restrictions)
    {
        if (context.GetEndpoint()?.Metadata.GetMetadata<AccountWriteMetadata>() is not { } write
            || AccountOf(context.User) is not { } account)
        {
            await next(context);
            return;
        }

        var ct = context.RequestAborted;
        var blocking = write.Write == AccountWrite.Messages
            ? await restrictions.MessagesBlockedAsync(account, ct)
            : await restrictions.ContentBlockedAsync(account, ct);
        if (blocking is null)
        {
            await next(context);
            return;
        }

        await RestrictedProblem(blocking).ExecuteAsync(context);
    }

    /// <summary>The answer to a write of a banned account.</summary>
    public static IResult RestrictedProblem(AccountRestriction restriction) =>
        TypedResults.Problem(
            statusCode: StatusCodes.Status403Forbidden,
            title: "Forbidden",
            detail: "The account is restricted by moderation.",
            extensions: new Dictionary<string, object?>
            {
                ["code"] = AccountWrites.RestrictedCode,
                ["restriction"] = restriction.Kind,
                ["until"] = restriction.Until,
                ["reason"] = restriction.ReasonTitle,
                ["note"] = restriction.Note,
            });

    private static Guid? AccountOf(ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true
        && Guid.TryParse((user.FindFirst("sub") ?? user.FindFirst(ClaimTypes.NameIdentifier))?.Value, out var id)
            ? id
            : null;
}
