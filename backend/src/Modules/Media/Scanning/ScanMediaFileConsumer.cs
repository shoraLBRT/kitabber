using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Platform.Modules.Media.Storage;
using Platform.Realtime;

namespace Platform.Modules.Media.Scanning;

/// <summary>
/// A file was uploaded and waits for the antivirus (E06-12, ADR-0182). The upload publishes it through the Media
/// module's outbox with the file's record, so the request never waits for the check. Internal to the module.
/// </summary>
/// <param name="MediaId">The uploaded file.</param>
public sealed record ScanMediaFile(Guid MediaId);

/// <summary>What the owner's pages hear when an uploaded file is found infected (<c>media.scan</c>).</summary>
/// <param name="MediaId">The file.</param>
/// <param name="Status"><c>infected</c>: the file is removed and cannot be attached.</param>
public sealed record MediaScanState(Guid MediaId, string Status);

/// <summary>
/// Checks an uploaded file with <see cref="IMalwareScanner"/> in the workers host (E06-12, ADR-0182). A clean file is
/// marked clean. An infected one is marked so, its original is removed from the storage — the delivery links and the
/// downloads lead nowhere, other modules no longer find it — and the owner's pages hear <c>media.scan</c>. A scanner
/// that cannot be reached is retried by the bus; the <see cref="MaxAttempts"/>-th failure leaves the file unchecked.
/// A repeated message of a checked file does nothing.
/// </summary>
public sealed partial class ScanMediaFileConsumer(
    MediaDbContext db,
    IObjectStorage storage,
    IMalwareScanner scanner,
    IRealtimePublisher realtime,
    TimeProvider time,
    ILogger<ScanMediaFileConsumer> logger) : IConsumer<ScanMediaFile>
{
    /// <summary>The realtime event of an infected upload, in the owner's topic.</summary>
    public const string EventType = "media.scan";

    /// <summary>
    /// The attempts before the check is given up. The bus retries a failed message three times in memory
    /// (Platform.Messaging), so it never runs out before this count.
    /// </summary>
    public const int MaxAttempts = 3;

    public async Task Consume(ConsumeContext<ScanMediaFile> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var ct = context.CancellationToken;
        var id = context.Message.MediaId;
        var file = await db.Files.SingleOrDefaultAsync(f => f.Id == id, ct);
        if (file is null || file.Scan != ScanStatus.Pending)
        {
            return;
        }

        file.StartScan();
        await db.SaveChangesAsync(ct);
        ScanVerdict verdict;
        try
        {
            await using var original = await storage.OpenReadAsync(file.StorageKey, ct);
            if (original is null)
            {
                LogMissing(logger, id);
                file.ScanGivenUp(time.GetUtcNow());
                await db.SaveChangesAsync(ct);
                return;
            }

            verdict = await scanner.ScanAsync(original, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            if (file.ScanAttempts < MaxAttempts)
            {
                LogRetried(logger, e, id, file.ScanAttempts);
                throw;
            }

            LogGivenUp(logger, e, id, file.ScanAttempts);
            file.ScanGivenUp(time.GetUtcNow());
            await db.SaveChangesAsync(ct);
            return;
        }

        file.Scanned(verdict, time.GetUtcNow());
        await db.SaveChangesAsync(ct);
        if (verdict.IsInfected)
        {
            LogInfected(logger, id, file.OwnerAccountId, verdict.Threat!);
            await RemoveAsync(file.StorageKey);
            await PublishAsync(file, ct);
        }
    }

    private async Task RemoveAsync(string key)
    {
        try
        {
            await storage.DeleteAsync(key, CancellationToken.None);
        }
#pragma warning disable CA1031 // The file is already marked infected and never served by the API; a leftover object is only logged.
        catch (Exception e)
#pragma warning restore CA1031
        {
            LogNotRemoved(logger, e, key);
        }
    }

    // The pages are told; a channel that cannot take it undoes nothing: the file is already refused.
    private async Task PublishAsync(MediaFile file, CancellationToken ct)
    {
        try
        {
            await realtime.PublishAsync(
                RealtimeTopic.Account(file.OwnerAccountId), EventType, new MediaScanState(file.Id, "infected"), ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            LogNotPublished(logger, e, file.Id);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The upload {MediaId} of {AccountId} is infected with {Threat}; its original is removed")]
    private static partial void LogInfected(ILogger logger, Guid mediaId, Guid accountId, string threat);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The original of {MediaId} is missing from the storage; the file is left unchecked")]
    private static partial void LogMissing(ILogger logger, Guid mediaId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Attempt {Attempt} to check {MediaId} with the antivirus failed; the bus retries it")]
    private static partial void LogRetried(ILogger logger, Exception exception, Guid mediaId, int attempt);

    [LoggerMessage(Level = LogLevel.Error, Message = "The antivirus check of {MediaId} failed {Attempts} times; the file is left unchecked")]
    private static partial void LogGivenUp(ILogger logger, Exception exception, Guid mediaId, int attempts);

    [LoggerMessage(Level = LogLevel.Error, Message = "The infected original {StorageKey} could not be removed")]
    private static partial void LogNotRemoved(ILogger logger, Exception exception, string storageKey);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The infected upload {MediaId} was not announced to its owner's pages")]
    private static partial void LogNotPublished(ILogger logger, Exception exception, Guid mediaId);
}
