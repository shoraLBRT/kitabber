using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Platform.Http;
using Platform.Http.Pagination;
using Platform.Http.Problems;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Media.Contracts;
using Platform.Modules.Notifications.Threads;
using Platform.Realtime;

namespace Platform.Modules.Notifications;

/// <summary>The person who acted, as a notification's row shows them: their personal blog (ADR-0093).</summary>
/// <param name="AccountId">The account of the person.</param>
/// <param name="BlogId">Their personal blog, the address of the row; <c>null</c> when they have none yet.</param>
/// <param name="Name">The blog's name; <c>null</c> until the owner sets it or when the person has no blog yet.</param>
/// <param name="Nickname">The short address without <c>@</c>; <c>null</c> until the owner sets it.</param>
/// <param name="AvatarSources">The avatar for every screen density, narrowest first; empty without an avatar.</param>
public sealed record NotificationActorView(
    Guid AccountId, Guid? BlogId, string? Name, string? Nickname, IReadOnlyList<ImageSource> AvatarSources);

/// <summary>
/// A row of the notification feed of the signed-in account (E12-02, E12-03, FR-NOTIFY, ADR-0093, ADR-0122): one
/// notification, or a group of the same kind — the reactions to one post or comment, the reposts of one post, the
/// comments under one post, the new subscribers of the blog — shown by its newest notification.
/// </summary>
/// <param name="Id">The newest notification of the row; the client marks the row read by it.</param>
/// <param name="Type">
/// <c>comment_reply</c>, <c>post_comment</c>, <c>reaction</c>, <c>mention</c>, <c>new_subscriber</c>, <c>repost</c>, <c>subscription_post</c>, <c>topic_transfer_offer</c>, <c>post_mention</c>, <c>post_reply</c>, <c>moderation_sanction</c>, <c>moderation_sanction_lifted</c>, <c>account_restricted</c>, <c>account_restriction_lifted</c>, <c>moderation_content_rejected</c>, <c>moderation_appeal_upheld</c>, <c>moderation_appeal_overturned</c>, <c>co_author_invitation</c> <c>telegram_post_proposal</c>, <c>telegram_post_edit</c> or <c>achievement_awarded</c>; the set grows
/// with the events of the spec, so a client shows an unknown type as a plain row.
/// </param>
/// <param name="Actor">Who acted last.</param>
/// <param name="PostId">The post the action is about or under; <c>null</c> for a subscription.</param>
/// <param name="CommentId">The comment the action is or is about; <c>null</c> when it is about a post or a blog.</param>
/// <param name="ReactionKind">The reaction (<c>like</c>); <c>null</c> for the other types.</param>
/// <param name="CreatedAt">When the newest action of the row happened.</param>
/// <param name="Read">Whether the recipient has seen every notification of the row.</param>
/// <param name="BlogId">
/// The blog or the topic the action is about: the subscribed blog, the blog of a new post, the topic offered to the
/// recipient (E11-12); <c>null</c> for the other types.
/// </param>
/// <param name="Group">The row's key, the same while new notifications join it; the client keeps one row per key.</param>
/// <param name="ActorCount">How many people the row stands for, 1 or more: «Имя и ещё 9» for 10.</param>
/// <param name="Moderation">
/// For <c>moderation_sanction</c>, <c>moderation_sanction_lifted</c>, <c>account_restricted</c>,
/// <c>account_restriction_lifted</c>, <c>moderation_content_rejected</c> and the two of a decided appeal (ADR-0192), the sanction, the ban or the content taken
/// off, and its reason; <c>null</c> for
/// the other types. Such a row names no actor: it is from «Модерация».
/// </param>
/// <param name="ThreadMuted">
/// For a row of a comment, whether the account unsubscribed from the comments of its post (E12-08, ADR-0214); <c>null</c> for
/// the rows no thread stands behind.
/// </param>
/// <param name="Achievement">
/// For <c>achievement_awarded</c>, the name of the achievement as it was when it was given (E16-14c, ADR-0260); <c>null</c>
/// for the other types. The actor of such a row is the recipient.
/// </param>
public sealed record NotificationView(
    Guid Id,
    string Type,
    NotificationActorView Actor,
    Guid? PostId,
    Guid? CommentId,
    string? ReactionKind,
    DateTimeOffset CreatedAt,
    bool Read,
    Guid? BlogId = null,
    string Group = "",
    int ActorCount = 1,
    NotificationModerationView? Moderation = null,
    bool? ThreadMuted = null,
    string? Achievement = null);

/// <summary>What a moderation notification tells (E15-04, ADR-0169).</summary>
/// <param name="Sanction">
/// <c>feed_exclusion</c>, <c>topic_removal</c>, <c>unpublishing</c>, <c>deletion</c> or <c>purge</c>; for a ban,
/// <c>general</c> or <c>messages</c>; for content the review queue took off (E15-16), <c>comment</c> or <c>image</c>.
/// </param>
/// <param name="Reason">The name of the reason; <c>null</c> for a sanction or a ban lifted.</param>
/// <param name="Note">The moderator's words to the author; <c>null</c> without any.</param>
/// <param name="Until">When a ban ends (E15-05); <c>null</c> for a ban for good and for the other types.</param>
/// <param name="Rule">
/// The point of the rules the reason stands on (E15-16, ADR-0190), such as <c>4</c>; <c>null</c> for «Другое» and
/// without a reason.
/// </param>
public sealed record NotificationModerationView(
    string Sanction, string? Reason, string? Note, DateTimeOffset? Until = null, string? Rule = null);

/// <summary>The number of the signed-in account's unread rows of the feed: the counter of the header.</summary>
/// <param name="Unread">How many rows of the feed have an unread notification (a group counts once).</param>
public sealed record UnreadNotificationsView(int Unread);

/// <summary>The rows the client has shown, to be marked read.</summary>
/// <param name="Ids">
/// The rows' newest notifications, 1 to <see cref="NotificationEndpoints.MaxMarked"/>; another's are ignored.
/// </param>
public sealed record MarkNotificationsReadRequest(IReadOnlyList<Guid>? Ids);

/// <summary>Where a page of the notification feed ends: the newest row first, then the larger key (ADR-0006).</summary>
public sealed record NotificationCursor(DateTimeOffset CreatedAt, string Group);

/// <summary>
/// The read side of the notifications in the API host (E12-02, E12-03, FR-NOTIFY, ADR-0093, ADR-0122): the feed of the
/// signed-in account, one row per group of the same kind, the newest row first, page by page with a cursor; the
/// number of the unread rows for the header's counter; marking the shown rows read, and marking all read, which
/// answer with the new number. No one reads or marks another's notifications. The person who acted is read from
/// Blogs (<see cref="IBlogDirectory"/>) for a whole page at once.
/// </summary>
public sealed class NotificationEndpoints : IApiEndpoints
{
    /// <summary>The most notifications one request marks read: a page of the feed at most.</summary>
    public const int MaxMarked = PageQuery.MaxLimit;

    public void MapV1(IEndpointRouteBuilder v1)
    {
        var own = v1.MapGroup("/notifications/me").WithTags("Notifications").RequireAuthorization();
        own.MapGet("/", GetFeedAsync)
            .Produces<CursorPage<NotificationView>>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("GetOwnNotifications")
            .WithSummary("The notification rows of the signed-in account, newest first, page by page with a cursor");
        own.MapGet("/{id:guid}", GetOneAsync)
            .Produces<NotificationView>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetOwnNotification")
            .WithSummary("One notification of the signed-in account, alone: what a browser push opens (E12-06)");
        own.MapGet("/unread", GetUnreadAsync)
            .Produces<UnreadNotificationsView>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("GetOwnUnreadNotifications")
            .WithSummary("The number of the unread notification rows of the signed-in account");
        own.MapPost("/read", MarkReadAsync)
            .AllowedWhileRestricted("Marking notifications read is part of reading.")
            .Produces<UnreadNotificationsView>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("MarkOwnNotificationsRead")
            .WithSummary("Marks the shown notification rows of the signed-in account read and gives the unread number");
        own.MapPost("/read-all", MarkAllReadAsync)
            .AllowedWhileRestricted("Marking notifications read is part of reading.")
            .Produces<UnreadNotificationsView>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("MarkAllOwnNotificationsRead")
            .WithSummary("Marks every notification of the signed-in account read and gives the unread number");
    }

    /// <summary>The name a type has in the API.</summary>
    public static string TypeName(NotificationType type) => type switch
    {
        NotificationType.CommentReply => "comment_reply",
        NotificationType.PostComment => "post_comment",
        NotificationType.Reaction => "reaction",
        NotificationType.Mention => "mention",
        NotificationType.NewSubscriber => "new_subscriber",
        NotificationType.Repost => "repost",
        NotificationType.SubscriptionPost => "subscription_post",
        NotificationType.TopicTransferOffer => "topic_transfer_offer",
        NotificationType.PostMention => "post_mention",
        NotificationType.PostReply => "post_reply",
        NotificationType.ModerationSanction => "moderation_sanction",
        NotificationType.ModerationSanctionLifted => "moderation_sanction_lifted",
        NotificationType.AccountRestricted => "account_restricted",
        NotificationType.AccountRestrictionLifted => "account_restriction_lifted",
        NotificationType.TopicMerged => "topic_merged",
        NotificationType.TopicOwnerAssigned => "topic_owner_assigned",
        NotificationType.TopicOwnerRemoved => "topic_owner_removed",
        NotificationType.CommentThreadDeleted => "comment_thread_deleted",
        NotificationType.ModerationContentRejected => "moderation_content_rejected",
        NotificationType.ModerationAppealUpheld => "moderation_appeal_upheld",
        NotificationType.ModerationAppealOverturned => "moderation_appeal_overturned",
        NotificationType.CoAuthorInvitation => "co_author_invitation",
        NotificationType.TelegramPostProposal => "telegram_post_proposal",
        NotificationType.TelegramPostEdit => "telegram_post_edit",
        NotificationType.AchievementAwarded => "achievement_awarded",
        _ => type.ToString().ToLowerInvariant(),
    };

    /// <summary>The problem of a mark-read request, or <c>null</c> when it is valid.</summary>
    public static string? MarkProblem(IReadOnlyList<Guid>? ids) => ids switch
    {
        null or { Count: 0 } => "Name at least one notification.",
        { Count: > MaxMarked } => $"At most {MaxMarked} notifications are marked at once.",
        _ => null,
    };

    private static async Task<IResult> GetFeedAsync(
        [AsParameters] PageQuery query,
        ClaimsPrincipal user,
        HttpContext http,
        NotificationsDbContext db,
        IBlogDirectory blogs,
        CancellationToken ct)
    {
        if (AccountOf(user) is not { } recipient)
        {
            return TypedResults.Unauthorized();
        }

        var page = query.ToRequest<NotificationCursor>();
        http.Response.Headers.CacheControl = "private, no-store";
        // One row per group (ADR-0122), placed by its newest notification: a new like lifts the row of its post up.
        var groups = db.Notifications.AsNoTracking()
            .Where(n => n.RecipientAccountId == recipient && n.OnSite)
            .GroupBy(n => n.GroupKey)
            .Select(g => new
            {
                g.Key,
                Latest = g.Max(n => n.CreatedAt),
                Actors = g.Select(n => n.ActorAccountId).Distinct().Count(),
                Unread = g.Count(n => n.ReadAt == null),
            });
        if (page.After is { } after)
        {
            groups = groups.Where(g => EF.Functions.LessThan(
                ValueTuple.Create(g.Latest, g.Key), ValueTuple.Create(after.CreatedAt, after.Group)));
        }

        var found = await groups
            .OrderByDescending(g => g.Latest).ThenByDescending(g => g.Key)
            .Take(page.FetchCount)
            .ToListAsync(ct);
        var result = page.ToPage(found, g => new NotificationCursor(g.Latest, g.Key));
        var keys = result.Items.Select(g => g.Key).ToList();
        var newest = (await db.Notifications.AsNoTracking()
                .Where(n => n.RecipientAccountId == recipient && n.OnSite && keys.Contains(n.GroupKey))
                .GroupBy(n => n.GroupKey)
                .Select(g => g.OrderByDescending(n => n.CreatedAt).ThenByDescending(n => n.Id).First())
                .ToListAsync(ct))
            .ToDictionary(n => n.GroupKey, StringComparer.Ordinal);
        var byOwner = await ActorsAsync(blogs, newest.Values.Select(n => n.ActorAccountId), ct);
        var muted = await MutedThreads.ReadAsync(db, newest.Values.Select(n => (recipient, n.Type, n.PostId)), ct);
        var views = result.Items.Where(g => newest.ContainsKey(g.Key))
            .Select(g => ViewOf(newest[g.Key], byOwner, g.Unread == 0, g.Key, g.Actors, muted))
            .ToList();
        return TypedResults.Ok(new CursorPage<NotificationView>(views, result.NextCursor));
    }

    // One notification alone, not its row: the service worker builds the text and the address of a push from it, so a
    // push names the person who acted even when the row has gathered others since. One turned off on the site is read
    // here too: its push needs the text (ADR-0212).
    private static async Task<IResult> GetOneAsync(
        Guid id, ClaimsPrincipal user, HttpContext http, NotificationsDbContext db, IBlogDirectory blogs, CancellationToken ct)
    {
        if (AccountOf(user) is not { } recipient)
        {
            return TypedResults.Unauthorized();
        }

        http.Response.Headers.CacheControl = "private, no-store";
        var notification = await db.Notifications.AsNoTracking()
            .SingleOrDefaultAsync(n => n.Id == id && n.RecipientAccountId == recipient, ct);
        if (notification is null)
        {
            return ApiProblems.NotFound();
        }

        var byOwner = await ActorsAsync(blogs, [notification.ActorAccountId], ct);
        var muted = await MutedThreads.ReadAsync(db, [(recipient, notification.Type, notification.PostId)], ct);
        return TypedResults.Ok(ViewOf(
            notification, byOwner, notification.ReadAt is not null, notification.GroupKey, 1, muted));
    }

    // The personal blogs of the people who acted, by their account.
    private static async Task<Dictionary<Guid, BlogCard>> ActorsAsync(
        IBlogDirectory blogs, IEnumerable<Guid> actors, CancellationToken ct)
    {
        var cards = await blogs.CardsAsync([], [.. actors.Distinct()], ct);
        return cards
            .Where(c => c.Kind == BlogKind.Personal && c.OwnerAccountId is not null)
            .GroupBy(c => c.OwnerAccountId!.Value)
            .ToDictionary(g => g.Key, g => g.First());
    }

    private static NotificationView ViewOf(
        Notification n, Dictionary<Guid, BlogCard> byOwner, bool read, string group, int actors, MutedThreads muted) =>
        new(
            n.Id,
            TypeName(n.Type),
            byOwner.TryGetValue(n.ActorAccountId, out var card)
                ? new NotificationActorView(n.ActorAccountId, card.Id, card.Name, card.Nickname, card.AvatarSources)
                : new NotificationActorView(n.ActorAccountId, null, null, null, []),
            n.PostId,
            n.CommentId,
            n.ReactionKind,
            n.CreatedAt,
            read,
            n.BlogId,
            group,
            actors,
            n.Sanction is { } sanction ? new NotificationModerationView(sanction, n.Reason, n.ReasonNote, n.Until, n.Rule)
                : null,
            MutedThreads.IsOfThread(n.Type, n.PostId) ? muted.Silence(n.RecipientAccountId, n.Type, n.PostId) : null,
            n.Achievement);

    private static async Task<IResult> GetUnreadAsync(
        ClaimsPrincipal user, HttpContext http, NotificationsDbContext db, CancellationToken ct)
    {
        if (AccountOf(user) is not { } recipient)
        {
            return TypedResults.Unauthorized();
        }

        http.Response.Headers.CacheControl = "private, no-store";
        return TypedResults.Ok(new UnreadNotificationsView(await UnreadAsync(db, recipient, ct)));
    }

    private static async Task<IResult> MarkReadAsync(
        MarkNotificationsReadRequest request,
        ClaimsPrincipal user,
        NotificationsDbContext db,
        TimeProvider time,
        IRealtimePublisher realtime,
        ILogger<NotificationEndpoints> logger,
        CancellationToken ct)
    {
        if (AccountOf(user) is not { } recipient)
        {
            return TypedResults.Unauthorized();
        }

        if (MarkProblem(request.Ids) is { } problem)
        {
            return ApiProblems.Validation(new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["ids"] = [problem],
            });
        }

        var ids = request.Ids!.Distinct().ToList();
        var now = time.GetUtcNow();
        // A named notification marks its row: every unread one of its group up to it, not one that came after the row
        // was shown. Only the recipient's own: another's id and a repeated mark change nothing.
        var marked = await db.Notifications
            .Where(n => n.RecipientAccountId == recipient && n.OnSite && n.ReadAt == null
                && db.Notifications.Any(s => s.RecipientAccountId == recipient && s.OnSite && ids.Contains(s.Id)
                    && s.GroupKey == n.GroupKey && s.CreatedAt >= n.CreatedAt))
            .ExecuteUpdateAsync(set => set.SetProperty(n => n.ReadAt, now), ct);
        await TellPagesAsync(realtime, logger, recipient, marked, ct);
        return TypedResults.Ok(new UnreadNotificationsView(await UnreadAsync(db, recipient, ct)));
    }

    private static async Task<IResult> MarkAllReadAsync(
        ClaimsPrincipal user,
        NotificationsDbContext db,
        TimeProvider time,
        IRealtimePublisher realtime,
        ILogger<NotificationEndpoints> logger,
        CancellationToken ct)
    {
        if (AccountOf(user) is not { } recipient)
        {
            return TypedResults.Unauthorized();
        }

        var now = time.GetUtcNow();
        var marked = await db.Notifications
            .Where(n => n.RecipientAccountId == recipient && n.OnSite && n.ReadAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(n => n.ReadAt, now), ct);
        await TellPagesAsync(realtime, logger, recipient, marked, ct);
        return TypedResults.Ok(new UnreadNotificationsView(await UnreadAsync(db, recipient, ct)));
    }

    // Rows marked read here change the counter in the account's other tabs too (E12-04, ADR-0123); a mark that changed
    // nothing tells no one.
    private static Task TellPagesAsync(
        IRealtimePublisher realtime, ILogger logger, Guid recipient, int marked, CancellationToken ct) =>
        marked == 0 ? Task.CompletedTask : NotificationEvents.PublishChangedAsync(realtime, logger, recipient, ct);

    // The unread rows, as the feed shows them: a group with several unread notifications counts once.
    private static Task<int> UnreadAsync(NotificationsDbContext db, Guid recipient, CancellationToken ct) =>
        db.Notifications
            .Where(n => n.RecipientAccountId == recipient && n.OnSite && n.ReadAt == null)
            .Select(n => n.GroupKey)
            .Distinct()
            .CountAsync(ct);

    // The account of a signed-in request: the sub claim of the access token (FR-ID-2).
    private static Guid? AccountOf(ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true
        && Guid.TryParse((user.FindFirst("sub") ?? user.FindFirst(ClaimTypes.NameIdentifier))?.Value, out var id)
            ? id
            : null;
}
