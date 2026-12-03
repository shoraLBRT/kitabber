using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Platform.Messaging;
using Platform.Modules.Media.Contracts;
using Platform.Modules.Media.Storage;

namespace Platform.Modules.Media.ImageChecks;

/// <summary>
/// An image was uploaded and waits for the classifier (E15-19, ADR-0187). The upload publishes it through the Media
/// module's outbox with the file's record. Internal to the module.
/// </summary>
/// <param name="MediaId">The uploaded image.</param>
public sealed record CheckImage(Guid MediaId);

/// <summary>
/// Scores an uploaded image with <see cref="IImageClassifier"/> in the workers host (E15-19, ADR-0187). Below the
/// threshold the image passes; at or above it the image is held — hidden from every reader — and
/// <see cref="ImageHeld"/> leaves through the module's outbox with the record (<see cref="CheckImageConsumerDefinition"/>),
/// so the review queue gets it exactly once. With the check off, or the original gone, the image is left unchecked. An
/// unreachable classifier throws and the bus retries; once the retries run out the image stays pending and shown. A
/// repeated message of a checked image does nothing.
/// </summary>
public sealed partial class CheckImageConsumer(
    MediaDbContext db,
    IObjectStorage storage,
    ImageCheckSettings settings,
    IImageClassifier classifier,
    TimeProvider time,
    ILogger<CheckImageConsumer> logger) : IConsumer<CheckImage>
{
    public async Task Consume(ConsumeContext<CheckImage> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var ct = context.CancellationToken;
        var id = context.Message.MediaId;
        var file = await db.Files.SingleOrDefaultAsync(f => f.Id == id, ct);
        if (file is null || file.ImageCheck != ImageCheckStatus.Pending)
        {
            return;
        }

        var now = time.GetUtcNow();
        if (settings.Provider == ImageClassifierProvider.Off)
        {
            file.ImageCheckSkipped(now);
            return;
        }

        double score;
        await using (var original = await storage.OpenReadAsync(file.StorageKey, ct))
        {
            if (original is null)
            {
                // The antivirus may have removed an infected original first (ADR-0182): such a file is never served.
                LogMissing(logger, id);
                file.ImageCheckSkipped(now);
                return;
            }

            score = await classifier.ScoreAsync(original, file.ContentType, ct);
        }

        if (file.ImageChecked(score, settings.Threshold, now))
        {
            LogHeld(logger, id, file.OwnerAccountId, score);
            await context.Publish(new ImageHeld(file.Id, file.OwnerAccountId, score, now), ct);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The image {MediaId} of {AccountId} scored {Score} and is held for a moderator")]
    private static partial void LogHeld(ILogger logger, Guid mediaId, Guid accountId, double score);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The original of {MediaId} is missing from the storage; the image is left unchecked")]
    private static partial void LogMissing(ILogger logger, Guid mediaId);
}

/// <summary>The inbox and the outbox of the Media schema for <see cref="CheckImageConsumer"/> (ADR-0005).</summary>
public sealed class CheckImageConsumerDefinition : ModuleConsumerDefinition<CheckImageConsumer, MediaDbContext>;
