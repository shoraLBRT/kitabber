using MassTransit;
using Microsoft.EntityFrameworkCore;
using Platform.Messaging;
using Platform.Modules.Identity.Contracts;

namespace Platform.Modules.Media.Gifs;

/// <summary>
/// A GIF an account keeps among its favourites (E06-11, ADR-0162): the provider's GIF as the search gave it — id,
/// title, addresses and size — so the list needs no call of the provider. One row per account and GIF.
/// </summary>
public sealed class GifFavourite
{
    public Guid Id { get; set; }

    public Guid OwnerAccountId { get; set; }

    public required string GifId { get; set; }

    public required string Title { get; set; }

    public required string PreviewUrl { get; set; }

    public required string OriginalUrl { get; set; }

    public int Width { get; set; }

    public int Height { get; set; }

    public DateTimeOffset AddedAt { get; set; }
}

/// <summary>
/// Erases the favourite GIFs (ADR-0162) and the records of Telegram copies (ADR-0240) of a deleted account (FR-ID-5,
/// ADR-0087). The removal and the inbox record are
/// saved together after it returns (<see cref="MediaAccountDeletedConsumerDefinition"/>); a repeat does nothing. The
/// name carries the module's: the queue is named after the consumer, and another module's consumer of the same event
/// under the same name would share it.
/// </summary>
public sealed class MediaAccountDeletedConsumer(MediaDbContext db) : IConsumer<AccountDeleted>
{
    public async Task Consume(ConsumeContext<AccountDeleted> context)
    {
        var account = context.Message.AccountId;
        db.GifFavourites.RemoveRange(await db.GifFavourites
            .Where(f => f.OwnerAccountId == account)
            .ToListAsync(context.CancellationToken));
        db.TelegramCopies.RemoveRange(await db.TelegramCopies
            .Where(c => c.OwnerAccountId == account)
            .ToListAsync(context.CancellationToken));
    }
}

/// <summary>The inbox of the Media schema for <see cref="MediaAccountDeletedConsumer"/> (ADR-0005).</summary>
public sealed class MediaAccountDeletedConsumerDefinition : ModuleConsumerDefinition<MediaAccountDeletedConsumer, MediaDbContext>;
