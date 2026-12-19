using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Platform.Messaging;
using Platform.Modules.Identity.Contracts;

namespace Platform.Modules.Identity.Lifecycle;

/// <summary>The account's freezing and deletion as its owner sees them (E03-11, ADR-0180).</summary>
/// <param name="FrozenAt">When the account was frozen; <c>null</c> while it is not.</param>
/// <param name="DeletionRequestedAt">When the owner asked to delete it; <c>null</c> when they did not.</param>
/// <param name="ErasureAt">When it is erased for good; until then the owner can restore it.</param>
/// <param name="Content">
/// What happens then to the posts and comments: <c>anonymize</c> or <c>delete</c>; <c>null</c> without a deletion.
/// </param>
public sealed record AccountLifecycleState(
    DateTimeOffset? FrozenAt, DateTimeOffset? DeletionRequestedAt, DateTimeOffset? ErasureAt, string? Content)
{
    internal static AccountLifecycleState Of(Account account) =>
        new(account.FrozenAt, account.DeletionRequestedAt, account.ErasureAt, account.DeletionContent);
}

/// <summary>
/// Freezes, unfreezes, deletes and restores an account by its owner's request (E03-11, ADR-0180). Every change saves
/// the account events with it (<see cref="AccountEventPublisher"/>): hiding and showing the profile is
/// <see cref="AccountFrozen"/> and <see cref="AccountUnfrozen"/>; the erasure after the waiting period is
/// <see cref="AccountDeleted"/> with the owner's choice for the posts and comments.
/// </summary>
public sealed class AccountLifecycle(IdentityDbContext db, IModuleOutbox<IdentityDbContext> publish, TimeProvider time)
{
    /// <summary>The account's state; <c>null</c> when there is no such account.</summary>
    public async Task<AccountLifecycleState?> GetAsync(Guid accountId, CancellationToken cancellationToken) =>
        await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == accountId, cancellationToken) is { } account
            ? AccountLifecycleState.Of(account)
            : null;

    public Task<AccountLifecycleState?> FreezeAsync(Guid accountId, CancellationToken cancellationToken) =>
        ChangeAsync(accountId, a => a.Freeze(time.GetUtcNow()), cancellationToken);

    public Task<AccountLifecycleState?> UnfreezeAsync(Guid accountId, CancellationToken cancellationToken) =>
        ChangeAsync(accountId, a => a.Unfreeze(), cancellationToken);

    /// <summary>Asks to delete the account; <paramref name="content"/> is one of <see cref="AccountContentFates"/>.</summary>
    public Task<AccountLifecycleState?> RequestDeletionAsync(
        Guid accountId, string content, CancellationToken cancellationToken)
    {
        if (!AccountContentFates.IsKnown(content))
        {
            throw new ArgumentException("Not a fate of the content.", nameof(content));
        }

        return ChangeAsync(accountId, a => a.RequestDeletion(content, time.GetUtcNow()), cancellationToken);
    }

    public Task<AccountLifecycleState?> RestoreAsync(Guid accountId, CancellationToken cancellationToken) =>
        ChangeAsync(accountId, a => a.CancelDeletion(), cancellationToken);

    /// <summary>
    /// Erases the accounts whose waiting period is over (ADR-0180) through <see cref="AccountDeletions"/>; returns how
    /// many. An account another instance erased first is skipped.
    /// </summary>
    public async Task<int> EraseDueAsync(AccountDeletions deletions, CancellationToken cancellationToken)
    {
        var before = time.GetUtcNow() - AccountLifecycleRules.ErasureDelay;
        var due = await db.Accounts.AsNoTracking()
            .Where(a => a.DeletionRequestedAt != null && a.DeletionRequestedAt <= before)
            .OrderBy(a => a.DeletionRequestedAt)
            .Select(a => a.Id)
            .Take(100)
            .ToListAsync(cancellationToken);
        var erased = 0;
        foreach (var id in due)
        {
            try
            {
                if (await deletions.DeleteAsync(id, cancellationToken))
                {
                    erased++;
                }
            }
            catch (DbUpdateConcurrencyException)
            {
                db.ChangeTracker.Clear();
            }
        }

        return erased;
    }

    private async Task<AccountLifecycleState?> ChangeAsync(
        Guid accountId, Action<Account> change, CancellationToken cancellationToken)
    {
        var account = await db.Accounts.SingleOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null)
        {
            return null;
        }

        change(account);
        await AccountEventPublisher.PublishAsync(db, publish, time, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return AccountLifecycleState.Of(account);
    }
}

/// <summary>
/// Erases the accounts whose waiting period is over (ADR-0180), and deletes the lines of the sign-in journal older than
/// its retention period (ADR-0266) and the device sessions past the refresh-token lifetime (ADR-0078), every
/// <c>Identity:Erasure:IntervalSeconds</c> (an hour by default; 0 turns it off on this instance). A failed round is
/// logged and the next one takes the same accounts and lines.
/// </summary>
internal sealed partial class AccountErasureService(
    IServiceScopeFactory scopes, TimeProvider time, IConfiguration configuration, ILogger<AccountErasureService> log)
    : BackgroundService
{
    public const string IntervalKey = "Identity:Erasure:IntervalSeconds";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var seconds = configuration.GetValue(IntervalKey, 3600);
        if (seconds <= 0)
        {
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(seconds), time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await RunRoundAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The host is stopping; the next start takes what is left.
        }
    }

    /// <summary>One round: what the timer runs every interval; a failure is logged, not thrown.</summary>
    internal async Task RunRoundAsync(CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var services = scope.ServiceProvider;
            await services.GetRequiredService<AccountLifecycle>()
                .EraseDueAsync(services.GetRequiredService<AccountDeletions>(), ct);
            // The lines of the sign-in journal past their retention period go in the same round (ADR-0266).
            await services.GetRequiredService<SignIn.SignInJournal>().PurgeAsync(ct);
            // So do the device sessions no refresh token can revive any more (E03-09a, ADR-0078).
            await services.GetRequiredService<SignIn.AccountSessions>().PurgeExpiredAsync(ct);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            LogEraseFailed(log, error);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Erasing the deleted accounts failed; it will be retried")]
    private static partial void LogEraseFailed(ILogger logger, Exception error);
}
