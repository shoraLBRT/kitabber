using System.Globalization;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Platform.Messaging;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Moderation.Contracts;
using Platform.Telegram.Contracts;

namespace Platform.Modules.Posts.Telegram;

/// <summary>Which posts may be announced in a channel (FR-TG-8, ADR-0257).</summary>
public static class TelegramAnnouncementRules
{
    /// <summary>The text of the announcement's link: the product's name is not in it, so it never needs renaming.</summary>
    public const string LinkText = "Читать полностью";

    /// <summary>
    /// Whether <paramref name="post"/> may be announced: a published post written on the platform — not carried over
    /// from a channel, so nothing goes back where it came from — and not a repost.
    /// </summary>
    public static bool IsExclusive(Post post)
    {
        ArgumentNullException.ThrowIfNull(post);
        return !post.IsDeleted && post.Status == PostStatus.Published && post.Origin == PostOrigin.Native
            && post.SourceChannel is null && post.RepostOfPostId is null && !post.IsHeldByModeration;
    }

    /// <summary>
    /// Whether <paramref name="post"/> may be announced now: <see cref="IsExclusive"/>, and not waiting for a moderator —
    /// the first posts of a new account are announced once premoderation lets them through (ADR-0188).
    /// </summary>
    public static async Task<bool> MayAnnounceAsync(Post post, IHeldContent held, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(held);
        return IsExclusive(post) && await held.PostHoldAsync(post.Id, ct) == PostHold.None;
    }
}

/// <summary>
/// The address of the site the announcements lead to (ADR-0257): without it the workers announce nothing and say so.
/// </summary>
/// <param name="SiteUrl">The origin of the site, without a slash at the end.</param>
public sealed record TelegramAnnouncementSite(string? SiteUrl)
{
    /// <summary>The setting as configured; a wrong value stops the host at the start.</summary>
    public static TelegramAnnouncementSite Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (configuration[PostsSettings.TelegramAnnouncementSiteUrlKey] is not { Length: > 0 } address)
        {
            return new((string?)null);
        }

        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
            || uri.PathAndQuery != "/" || uri.Fragment.Length > 0)
        {
            throw new InvalidOperationException(
                $"{PostsSettings.TelegramAnnouncementSiteUrlKey} = '{address}': expected the origin of the site, such as https://example.org.");
        }

        return new(uri.GetLeftPart(UriPartial.Authority));
    }

    /// <summary>The address of <paramref name="postId"/> on the site, the one the notification mails give.</summary>
    public Uri? PostUrl(Guid postId) => SiteUrl is null ? null : new Uri($"{SiteUrl}/u/-/{postId}");
}

/// <summary>
/// The announcements in the workers (FR-TG-8, E19-19, ADR-0257): an asked one goes to the gateway unless its post or its
/// channel changed meanwhile; the gateway's answer settles it. The changes are saved with the consumer's inbox record.
/// </summary>
public sealed class TelegramAnnouncements(
    PostsDbContext db,
    IBlogChannels channels,
    IHeldContent held,
    ITelegramGateway gateway,
    TelegramAnnouncementSite site,
    TimeProvider time)
{
    /// <summary>An asked announcement leaves for the gateway, or fails with the reason it cannot.</summary>
    public async Task SendAsync(Guid announcementId, CancellationToken ct)
    {
        var row = await db.TelegramAnnouncements.SingleOrDefaultAsync(a => a.Id == announcementId, ct);
        if (row is not { Status: TelegramAnnouncementStatus.Sending })
        {
            return;
        }

        var post = await db.Posts.AsNoTracking().SingleOrDefaultAsync(p => p.Id == row.PostId, ct);
        if (post is null || !await TelegramAnnouncementRules.MayAnnounceAsync(post, held, ct) || site.PostUrl(post.Id) is not { } url)
        {
            row.Fail(TelegramAnnouncementFailureReason.Unavailable);
            return;
        }

        var announcing = await channels.AnnouncingChannelsAsync(row.AccountId, ct);
        if (!announcing.Any(c => c.Channel == row.Channel)
            || !long.TryParse(row.Channel, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var chat))
        {
            row.Fail(TelegramAnnouncementFailureReason.Off);
            return;
        }

        await gateway.AnnounceAsync(
            new SendTelegramAnnouncement(
                row.Id, chat, post.Title ?? string.Empty, DraftListEndpoints.ExcerptOf(post.Body), url,
                TelegramAnnouncementRules.LinkText),
            ct);
    }

    /// <summary>The gateway published it: its message is remembered, so the relay never carries it back.</summary>
    public async Task SentAsync(TelegramAnnouncementSent answer, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(answer);
        var row = await db.TelegramAnnouncements.SingleOrDefaultAsync(a => a.Id == answer.RequestId, ct);
        row?.Sent(answer.MessageId, time.GetUtcNow());
    }

    /// <summary>The gateway could not publish it.</summary>
    public async Task NotSentAsync(TelegramAnnouncementNotSent answer, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(answer);
        var row = await db.TelegramAnnouncements.SingleOrDefaultAsync(a => a.Id == answer.RequestId, ct);
        row?.Fail(answer.Failure == TelegramAnnouncementFailure.NoAccess
            ? TelegramAnnouncementFailureReason.NoAccess
            : TelegramAnnouncementFailureReason.Rejected);
    }
}

/// <summary>The announcements asked for and the gateway's answers (ADR-0257).</summary>
public sealed class TelegramAnnouncementConsumer(TelegramAnnouncements announcements)
    : IConsumer<TelegramAnnouncementRequested>, IConsumer<TelegramAnnouncementSent>, IConsumer<TelegramAnnouncementNotSent>
{
    public Task Consume(ConsumeContext<TelegramAnnouncementRequested> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return announcements.SendAsync(context.Message.AnnouncementId, context.CancellationToken);
    }

    public Task Consume(ConsumeContext<TelegramAnnouncementSent> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return announcements.SentAsync(context.Message, context.CancellationToken);
    }

    public Task Consume(ConsumeContext<TelegramAnnouncementNotSent> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return announcements.NotSentAsync(context.Message, context.CancellationToken);
    }
}

/// <summary>The inbox of the Posts schema for <see cref="TelegramAnnouncementConsumer"/> (ADR-0005).</summary>
public sealed class TelegramAnnouncementConsumerDefinition
    : ModuleConsumerDefinition<TelegramAnnouncementConsumer, PostsDbContext>;
