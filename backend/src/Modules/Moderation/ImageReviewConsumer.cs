using System.Globalization;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Platform.Messaging;
using Platform.Modules.Media.Contracts;
using Platform.Modules.Moderation.Contracts;

namespace Platform.Modules.Moderation;

/// <summary>
/// Queues an image the classifier held for a moderator (E15-19, ADR-0187): an item of the review queue of the kind
/// <see cref="SpamContentKinds.Image"/>, held, with the reason <see cref="Reason"/> and the score in its text. The item
/// and the inbox record are saved together after it returns (<see cref="ImageReviewConsumerDefinition"/>); an image
/// already waiting is not queued twice.
/// </summary>
public sealed class ImageReviewConsumer(ModerationDbContext db) : IConsumer<ImageHeld>
{
    /// <summary>The reason of the item: the classifier's score reached the threshold.</summary>
    public const string Reason = "image_risk";

    public async Task Consume(ConsumeContext<ImageHeld> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var held = context.Message;
        var waiting = await db.ReviewItems.AnyAsync(
            i => i.ContentKind == SpamContentKinds.Image && i.ContentId == held.MediaId && i.Status == ReviewStatuses.Pending,
            context.CancellationToken);
        if (waiting)
        {
            return;
        }

        db.ReviewItems.Add(ReviewItem.Pending(
            SpamContentKinds.Image,
            held.MediaId,
            Guid.Empty,
            held.OwnerAccountId,
            TextOf(held.Score),
            [Reason],
            held: true,
            held.At));
    }

    /// <summary>What the queue shows for the image: its score in Russian, with two decimals.</summary>
    public static string TextOf(double score) =>
        "Изображение, оценка риска " + score.ToString("0.00", CultureInfo.GetCultureInfo("ru-RU"));
}

/// <summary>The inbox of the Moderation schema for <see cref="ImageReviewConsumer"/> (ADR-0005).</summary>
public sealed class ImageReviewConsumerDefinition : ModuleConsumerDefinition<ImageReviewConsumer, ModerationDbContext>;
