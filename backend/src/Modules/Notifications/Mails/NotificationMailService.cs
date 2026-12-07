using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Platform.Modules.Notifications.Mails;

/// <summary>
/// One pass over the letters that are due (E12-07, ADR-0213): the instant mails, then the digest, each account in a scope
/// and a transaction of its own, so one that fails neither holds nor undoes the others.
/// </summary>
public sealed partial class NotificationMailPass(IServiceScopeFactory scopes, ILogger<NotificationMailPass> log)
{
    /// <summary>The most accounts of each kind one pass takes; the rest wait for the next.</summary>
    public const int BatchSize = 200;

    /// <summary>Writes the letters due now; how many.</summary>
    public async Task<int> RunAsync(CancellationToken ct) =>
        await EachAsync<InstantMails>((m, c) => m.DueAsync(BatchSize, c), (m, a, c) => m.SendAsync(a, c), ct)
        + await EachAsync<DigestMails>((m, c) => m.DueAsync(BatchSize, c), (m, a, c) => m.SendAsync(a, c), ct);

    private async Task<int> EachAsync<TMails>(
        Func<TMails, CancellationToken, Task<List<Guid>>> due,
        Func<TMails, Guid, CancellationToken, Task<bool>> send,
        CancellationToken ct)
        where TMails : notnull
    {
        List<Guid> accounts;
        await using (var scope = scopes.CreateAsyncScope())
        {
            accounts = await due(scope.ServiceProvider.GetRequiredService<TMails>(), ct);
        }

        var sent = 0;
        foreach (var account in accounts)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                if (await send(scope.ServiceProvider.GetRequiredService<TMails>(), account, ct))
                {
                    sent++;
                }
            }
            catch (Exception error) when (error is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                LogLetterFailed(log, error, typeof(TMails).Name, account);
            }
        }

        return sent;
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "{Kind}: the letter to {AccountId} was not written; the next pass tries again")]
    private static partial void LogLetterFailed(ILogger logger, Exception error, string kind, Guid accountId);
}

/// <summary>
/// Runs <see cref="NotificationMailPass"/> in the workers host every <c>Notifications:Mail:IntervalSeconds</c>, when the
/// mails are on (ADR-0213).
/// </summary>
internal sealed partial class NotificationMailService(
    NotificationMailPass pass, NotificationMailSettings settings, TimeProvider time, ILogger<NotificationMailService> log)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!settings.Enabled || settings.Interval <= TimeSpan.Zero)
        {
            return;
        }

        using var timer = new PeriodicTimer(settings.Interval, time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await pass.RunAsync(stoppingToken);
                }
                catch (Exception error) when (error is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    LogPassFailed(log, error);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The host is stopping; the next instance goes on from the saved marks.
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The pass of the notification mails failed; the next one tries again")]
    private static partial void LogPassFailed(ILogger logger, Exception error);
}
