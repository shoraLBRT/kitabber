using System.Globalization;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Platform.Messaging;
using Platform.Modules.Blogs.Contracts;
using Platform.Telegram.Contracts;

namespace Platform.Modules.Blogs.Channels;

/// <summary>What became of a confirmation of a channel.</summary>
public enum ChannelLinkOutcome
{
    Linked,

    /// <summary>No open request, or the code was not seen in a channel yet.</summary>
    NotSeen,

    /// <summary>The code is older than <see cref="ChannelLinkRules.CodeLifetime"/>.</summary>
    Expired,

    /// <summary>The channel is linked to another blog: one channel, one blog.</summary>
    Taken,
}

/// <summary>The link of channels to blogs (FR-TG-1, ADR-0238): the code, the confirmation and the unlink.</summary>
public sealed class ChannelLinks(BlogsDbContext db, TimeProvider time)
{
    /// <summary>A fresh code for the blog; the open request of the blog, if any, is replaced.</summary>
    public async Task<ChannelLinkRequest> RequestAsync(Guid subsiteId, Guid accountId, CancellationToken ct)
    {
        await db.ChannelLinkRequests.Where(r => r.SubsiteId == subsiteId).ExecuteDeleteAsync(ct);
        var request = ChannelLinkRequest.Create(subsiteId, accountId, time.GetUtcNow());
        db.ChannelLinkRequests.Add(request);
        await db.SaveChangesAsync(ct);
        return request;
    }

    /// <summary>
    /// A post of a channel naming an open code: the channel is noted on the request, to be confirmed by the author. A
    /// message of a group, a code without an open request and an expired code change nothing. The bot sees the posts of
    /// a channel only as its administrator, and only an administrator posts there.
    /// </summary>
    public async Task<bool> SeeAsync(TelegramMessageReceived message, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (message.Chat.Kind != TelegramChatKind.Channel || message.Forward is not null)
        {
            return false;
        }

        var codes = ChannelLinkRules.CodesIn(message.Text);
        if (codes.Count == 0)
        {
            return false;
        }

        var requests = await db.ChannelLinkRequests.Where(r => codes.Contains(r.Code)).ToListAsync(ct);
        var now = time.GetUtcNow();
        var channel = message.Chat.Id.ToString(CultureInfo.InvariantCulture);
        var seen = false;
        foreach (var request in requests)
        {
            seen |= request.See(channel, message.Chat.Title, ChannelLinkRules.ChannelUrl(message.Chat.Username), now);
        }

        if (seen)
        {
            await db.SaveChangesAsync(ct);
        }

        return seen;
    }

    /// <summary>
    /// The author confirms the channel the code was seen in: the channel is linked to the blog and the request is closed.
    /// A channel already linked to this blog stays as it is.
    /// </summary>
    public async Task<(ChannelLinkOutcome Outcome, BlogChannel? Channel)> ConfirmAsync(Guid subsiteId, CancellationToken ct)
    {
        var request = await db.ChannelLinkRequests.SingleOrDefaultAsync(r => r.SubsiteId == subsiteId, ct);
        if (request?.Channel is not { } channel)
        {
            return (ChannelLinkOutcome.NotSeen, null);
        }

        var now = time.GetUtcNow();
        if (request.IsExpired(now))
        {
            return (ChannelLinkOutcome.Expired, null);
        }

        var existing = await db.Channels.SingleOrDefaultAsync(c => c.Channel == channel, ct);
        if (existing is not null && existing.SubsiteId != subsiteId)
        {
            return (ChannelLinkOutcome.Taken, null);
        }

        var linked = existing ?? BlogChannel.Link(
            subsiteId, channel, request.ChannelUrl is { } url ? new Uri(url) : null, now);
        if (existing is null)
        {
            db.Channels.Add(linked);
        }

        db.ChannelLinkRequests.Remove(request);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException) when (existing is null)
        {
            // Another blog confirmed the same channel at the same moment.
            return (ChannelLinkOutcome.Taken, null);
        }

        return (ChannelLinkOutcome.Linked, linked);
    }

    /// <summary>
    /// Unlinks a channel of the blog: its posts are no longer carried over, and <see cref="ChannelUnlinked"/> goes out in
    /// the same transaction, for the guest comments to be erased and, when <paramref name="hidePosts"/>, the carried-over
    /// posts to be taken off (ADR-0256). <c>false</c> when it is not the blog's.
    /// </summary>
    public async Task<bool> UnlinkAsync(
        Guid subsiteId,
        Guid accountId,
        string channel,
        bool hidePosts,
        IModuleOutbox<BlogsDbContext> outbox,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(outbox);
        var linked = await db.Channels.SingleOrDefaultAsync(c => c.SubsiteId == subsiteId && c.Channel == channel, ct);
        if (linked is null)
        {
            return false;
        }

        db.Channels.Remove(linked);
        await outbox.Publish(new ChannelUnlinked(subsiteId, accountId, channel, hidePosts, time.GetUtcNow()), ct);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Unlinked at the same moment from another tab: that one announced it.
            return false;
        }

        return true;
    }
}

/// <summary><see cref="IBlogChannels"/> over the schema <c>blogs</c>.</summary>
internal sealed class BlogChannels(BlogsDbContext db) : IBlogChannels
{
    public async Task<Guid?> BlogOfAsync(string channel, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(channel);
        return await db.Channels.AsNoTracking()
            .Where(c => c.Channel == channel)
            .Select(c => (Guid?)c.SubsiteId)
            .SingleOrDefaultAsync(cancellationToken);
    }

    public async Task<ChannelRelay?> RelayOfAsync(string channel, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(channel);
        var found = await db.Channels.AsNoTracking()
            .Where(c => c.Channel == channel)
            .Join(db.Subsites, c => c.SubsiteId, s => s.Id, (c, s) => new
            {
                c.SubsiteId,
                s.OwnerAccountId,
                c.RelayMode,
                c.TopicId,
                c.FilterHashtag,
                c.FilterKinds,
                c.FilterMinLength,
            })
            .SingleOrDefaultAsync(cancellationToken);
        if (found?.OwnerAccountId is not { } owner)
        {
            return null;
        }

        // A topic hidden or merged since the author chose it takes no posts: they go to the blog (ADR-0249).
        var topic = found.TopicId is { } chosen
            && await db.Subsites.AnyAsync(
                s => s.Id == chosen && s.Type == SubsiteType.Topic && !s.HiddenByAdmin && s.MergedIntoId == null, cancellationToken)
                ? chosen
                : (Guid?)null;
        return new ChannelRelay(
            topic ?? found.SubsiteId,
            owner,
            found.RelayMode,
            new ChannelFilter(found.FilterHashtag, found.FilterKinds, found.FilterMinLength));
    }

    public async Task<bool> TakesGuestCommentsAsync(string channel, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(channel);
        return await db.Channels.AsNoTracking().AnyAsync(c => c.Channel == channel && c.TakesGuestComments, cancellationToken);
    }

    public async Task<IReadOnlyList<AnnouncedChannel>> AnnouncingChannelsAsync(Guid ownerAccountId, CancellationToken cancellationToken) =>
        await db.Channels.AsNoTracking()
            .Where(c => c.Announces)
            .Join(db.Subsites.Where(s => s.OwnerAccountId == ownerAccountId), c => c.SubsiteId, s => s.Id, (c, _) => c)
            .OrderBy(c => c.LinkedAt)
            .Select(c => new AnnouncedChannel(c.Channel, c.Url))
            .ToListAsync(cancellationToken);
}

/// <summary>Looks for the link codes in the posts of channels (ADR-0238).</summary>
public sealed class ChannelLinkCodeConsumer(ChannelLinks links) : IConsumer<TelegramMessageReceived>
{
    public async Task Consume(ConsumeContext<TelegramMessageReceived> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        await links.SeeAsync(context.Message, context.CancellationToken);
    }
}

/// <summary>The inbox of the Blogs schema for <see cref="ChannelLinkCodeConsumer"/> (ADR-0005).</summary>
public sealed class ChannelLinkCodeConsumerDefinition : ModuleConsumerDefinition<ChannelLinkCodeConsumer, BlogsDbContext>;
