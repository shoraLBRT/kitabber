using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Platform.Http;
using Platform.Http.Problems;
using Platform.Messaging;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Moderation.Contracts;

namespace Platform.Modules.Posts.Telegram;

/// <summary>The announcements of a post in the author's channels (FR-TG-8, ADR-0257).</summary>
/// <param name="Announceable">
/// Whether the post may be announced: published, written on the platform, not a repost and not waiting for a moderator.
/// </param>
/// <param name="Channels">
/// The channels with announcements on, in the order they were linked, and those where the post was announced before.
/// </param>
public sealed record TelegramAnnouncementView(bool Announceable, IReadOnlyList<TelegramAnnouncementChannelView> Channels);

/// <summary>The announcement of a post in one channel.</summary>
/// <param name="Channel">The channel's identifier in Telegram.</param>
/// <param name="Url">The public link to the channel; <c>null</c> for a private one.</param>
/// <param name="Status"><c>ready</c> — not announced yet, <c>sending</c>, <c>sent</c> or <c>failed</c>.</param>
/// <param name="Failure">
/// Why it failed: <c>no_access</c> — the bot may not post in the channel, <c>rejected</c> — Telegram refused the message,
/// <c>off</c> — the announcements of the channel were turned off, <c>unavailable</c> — announcements cannot be sent now.
/// </param>
/// <param name="MessageUrl">The announcement in a public channel, once sent.</param>
/// <param name="SentAt">When it was sent.</param>
public sealed record TelegramAnnouncementChannelView(
    string Channel, string? Url, string Status, string? Failure, string? MessageUrl, DateTimeOffset? SentAt);

/// <summary>
/// <c>/api/v1/posts/{id}/telegram-announcement</c> (E19-19, FR-TG-8, ADR-0257): the author of a post written on the
/// platform announces it with one action in every linked channel whose announcements they turned on — the bot publishes
/// the title, the excerpt and the link with the post's picture. A post is announced in a channel once; a failed
/// announcement may be asked again.
/// </summary>
public sealed class TelegramAnnouncementEndpoints : IApiEndpoints
{
    public const string NotAnnounceableCode = "post_not_announceable";
    public const string NothingToAnnounceCode = "nothing_to_announce";

    private static readonly Dictionary<TelegramAnnouncementFailureReason, string> _failureNames = new()
    {
        [TelegramAnnouncementFailureReason.NoAccess] = "no_access",
        [TelegramAnnouncementFailureReason.Rejected] = "rejected",
        [TelegramAnnouncementFailureReason.Off] = "off",
        [TelegramAnnouncementFailureReason.Unavailable] = "unavailable",
    };

    public void MapV1(IEndpointRouteBuilder v1)
    {
        var announcement = v1.MapGroup("/posts/{id:guid}/telegram-announcement").WithTags("Posts").RequireAuthorization();
        announcement.MapGet("", GetAsync)
            .Produces<TelegramAnnouncementView>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetTelegramAnnouncement")
            .WithSummary("The announcements of the author's post in their Telegram channels");
        announcement.MapPost("", AnnounceAsync)
            .RequiresUnrestrictedAccount()
            .Produces<TelegramAnnouncementView>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("AnnounceInTelegram")
            .WithSummary("Announces the author's post in every Telegram channel with announcements on where it is not announced yet");
    }

    private static async Task<IResult> GetAsync(
        Guid id, ClaimsPrincipal user, PostsDbContext db, IBlogChannels channels, IHeldContent held, CancellationToken ct)
    {
        if (PostEndpoints.AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        var post = await db.Posts.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, ct);
        if (PostEndpoints.ChangeProblem(post, account) is { } refused)
        {
            return refused;
        }

        var announcing = await channels.AnnouncingChannelsAsync(account, ct);
        var rows = await db.TelegramAnnouncements.AsNoTracking().Where(a => a.PostId == id).ToListAsync(ct);
        return TypedResults.Ok(View(await TelegramAnnouncementRules.MayAnnounceAsync(post!, held, ct), announcing, rows));
    }

    private static async Task<IResult> AnnounceAsync(
        Guid id,
        ClaimsPrincipal user,
        PostsDbContext db,
        IBlogChannels channels,
        IHeldContent held,
        IModuleOutbox<PostsDbContext> outbox,
        TimeProvider time,
        CancellationToken ct)
    {
        if (PostEndpoints.AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        var post = await db.Posts.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, ct);
        if (PostEndpoints.ChangeProblem(post, account) is { } refused)
        {
            return refused;
        }

        if (!await TelegramAnnouncementRules.MayAnnounceAsync(post!, held, ct))
        {
            return ApiProblems.Conflict(
                NotAnnounceableCode, "Анонсировать можно только опубликованный пост, написанный на платформе.");
        }

        var announcing = await channels.AnnouncingChannelsAsync(account, ct);
        var rows = await db.TelegramAnnouncements.Where(a => a.PostId == id).ToListAsync(ct);
        var now = time.GetUtcNow();
        var asked = new List<TelegramAnnouncement>();
        foreach (var channel in announcing)
        {
            if (rows.SingleOrDefault(r => r.Channel == channel.Channel) is { } row)
            {
                if (row.Retry(now))
                {
                    asked.Add(row);
                }
            }
            else
            {
                var added = TelegramAnnouncement.Request(id, channel.Channel, account, now);
                db.TelegramAnnouncements.Add(added);
                rows.Add(added);
                asked.Add(added);
            }
        }

        if (asked.Count == 0)
        {
            return ApiProblems.Conflict(
                NothingToAnnounceCode,
                announcing.Count == 0
                    ? "Включите анонсы в настройках канала."
                    : "Пост уже анонсирован во всех каналах.");
        }

        foreach (var row in asked)
        {
            await outbox.Publish(new TelegramAnnouncementRequested(row.Id), ct);
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Two requests at once: the other one announces.
            return ApiProblems.Conflict(NothingToAnnounceCode, "Пост уже анонсируется.");
        }

        return TypedResults.Accepted(
            $"/api/v1/posts/{id}/telegram-announcement", View(true, announcing, rows));
    }

    private static TelegramAnnouncementView View(
        bool announceable, IReadOnlyList<AnnouncedChannel> announcing, IReadOnlyList<TelegramAnnouncement> rows)
    {
        var views = announcing
            .Select(c => View(c.Channel, c.Url, rows.SingleOrDefault(r => r.Channel == c.Channel)))
            .Concat(rows
                .Where(r => announcing.All(c => c.Channel != r.Channel))
                .OrderBy(r => r.RequestedAt)
                .Select(r => View(r.Channel, null, r)))
            .ToList();
        return new TelegramAnnouncementView(announceable, views);
    }

    private static TelegramAnnouncementChannelView View(string channel, string? url, TelegramAnnouncement? row) =>
        row is null
            ? new(channel, url, "ready", null, null, null)
            : new(
                channel,
                url,
                row.Status switch
                {
                    TelegramAnnouncementStatus.Sent => "sent",
                    TelegramAnnouncementStatus.Failed => "failed",
                    _ => "sending",
                },
                row.Failure is { } failure ? _failureNames[failure] : null,
                row is { Status: TelegramAnnouncementStatus.Sent, MessageId: { } message } && url is not null
                    ? $"{url.TrimEnd('/')}/{message}"
                    : null,
                row.SentAt);
}
