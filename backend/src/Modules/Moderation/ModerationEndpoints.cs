using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Platform.Http;
using Platform.Http.Problems;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Moderation.Contracts;
using Platform.Modules.Posts.Contracts;

namespace Platform.Modules.Moderation;

/// <summary>What a moderator gives with a sanction: the reason's code and, if they like, words to the author.</summary>
/// <param name="Reason">A code of <c>GET /api/v1/moderation/reasons</c>.</param>
/// <param name="Note">Up to 1000 characters; required with the reason <c>other</c>.</param>
public sealed record SanctionRequest(string? Reason, string? Note);

/// <summary>The moderation warning over a post (E15-06, ADR-0198): the explanation readers see above it.</summary>
/// <param name="Text">Up to 500 characters, required; spaces around are trimmed.</param>
public sealed record WarningRequest(string? Text);

/// <summary>
/// The ground of a block on a request of an authority (E15-07, ADR-0191): who asked, the document and, if the admin
/// likes, words to the author. The reason is always «Запрещённое законом».
/// </summary>
/// <param name="Authority">Who asked: an authority or a court; up to 200 characters, required.</param>
/// <param name="Document">The document: its number, date or address; up to 500 characters, required.</param>
/// <param name="Note">Up to 1000 characters.</param>
public sealed record LegalBlockRequest(string? Authority, string? Document, string? Note);

/// <summary>A sanction that holds on a post.</summary>
/// <param name="Id">The sanction.</param>
/// <param name="PostId">The post.</param>
/// <param name="Kind"><c>feed_exclusion</c>, <c>topic_removal</c>, <c>unpublishing</c> or <c>deletion</c>.</param>
/// <param name="Reason">The reason's code.</param>
/// <param name="Note">The moderator's words to the author; <c>null</c> without any.</param>
/// <param name="AppliedBy">The moderator who put it.</param>
/// <param name="AppliedAt">When it was put.</param>
/// <param name="FromBlogId">For <c>topic_removal</c>, the topic the post was removed from.</param>
/// <param name="Authority">For <c>legal_block</c>, who asked (ADR-0191).</param>
/// <param name="Document">For <c>legal_block</c>, the document of the request.</param>
public sealed record SanctionView(
    Guid Id,
    Guid PostId,
    string Kind,
    string Reason,
    string? Note,
    Guid AppliedBy,
    DateTimeOffset AppliedAt,
    Guid? FromBlogId,
    string? Authority = null,
    string? Document = null);

/// <summary>A line of the journal of the moderators' actions, newest first.</summary>
/// <param name="Id">The number of the line in the order of writing.</param>
/// <param name="At">When the action happened.</param>
/// <param name="ActorAccountId">The moderator or admin who acted.</param>
/// <param name="Action">
/// <c>applied</c> or <c>lifted</c>; for a decision of the review queue, <c>approved</c> or <c>rejected</c>.
/// </param>
/// <param name="Kind">
/// The sanction: one of the kinds of a sanction, <c>purge</c>, or a ban of an account — <c>ban_general</c> or
/// <c>ban_messages</c>; or a decision of the review queue — <c>review_post</c> or <c>review_comment</c>; or an
/// administrator's action on a topic — <c>topic_hide</c>, <c>topic_show</c>, <c>topic_rename</c>, <c>topic_merge</c>,
/// <c>topic_owner</c> (ADR-0176); or a mark of authenticity of a blog put or taken — <c>blog_verification</c>
/// (ADR-0259).
/// </param>
/// <param name="PostId">The post; <c>null</c> for a ban.</param>
/// <param name="AuthorAccountId">The post's author, or the banned account.</param>
/// <param name="Reason">The reason's code; <c>null</c> for a lift.</param>
/// <param name="Note">The moderator's words; <c>null</c> without any.</param>
/// <param name="SanctionId">
/// The sanction, the ban or the item of the review queue; for a merge of topics, the topic that took the merged one;
/// <c>null</c> for a purge and the other actions on topics.
/// </param>
/// <param name="Until">The term of a ban put; <c>null</c> for a ban for good and for everything else.</param>
/// <param name="TopicId">The topic of an administrator's action on a topic (ADR-0176); <c>null</c> for everything else.</param>
/// <param name="Authority">Who asked for a legal block put (ADR-0191); <c>null</c> for everything else.</param>
/// <param name="Document">The document of the request of a legal block put; <c>null</c> for everything else.</param>
/// <param name="CommentId">The comment of a sanction of a comment and of its appeal (ADR-0225); <c>null</c> for the rest.</param>
public sealed record JournalEntryView(
    long Id,
    DateTimeOffset At,
    Guid ActorAccountId,
    string Action,
    string Kind,
    Guid? PostId,
    Guid AuthorAccountId,
    string? Reason,
    string? Note,
    Guid? SanctionId,
    DateTimeOffset? Until = null,
    Guid? TopicId = null,
    string? Authority = null,
    string? Document = null,
    Guid? CommentId = null);

/// <summary>What a moderator gives with a ban: the reason, words to the account and the term.</summary>
/// <param name="Reason">A code of <c>GET /api/v1/moderation/reasons</c>.</param>
/// <param name="Note">Up to 1000 characters; required with the reason <c>other</c>.</param>
/// <param name="Until">When the ban ends by itself, in the future; <c>null</c> for a ban for good.</param>
public sealed record BanRequest(string? Reason, string? Note, DateTimeOffset? Until);

/// <summary>A ban that holds on an account.</summary>
/// <param name="Id">The ban.</param>
/// <param name="AccountId">The banned account.</param>
/// <param name="Kind"><c>general</c> (the account only reads) or <c>messages</c> (it writes no messages).</param>
/// <param name="Until">When it ends by itself; <c>null</c> for good.</param>
/// <param name="Reason">The reason's code.</param>
/// <param name="Note">The moderator's words; <c>null</c> without any.</param>
/// <param name="AppliedBy">The moderator who put it.</param>
/// <param name="AppliedAt">When it was put.</param>
public sealed record BanView(
    Guid Id,
    Guid AccountId,
    string Kind,
    DateTimeOffset? Until,
    string Reason,
    string? Note,
    Guid AppliedBy,
    DateTimeOffset AppliedAt);

/// <summary>
/// The moderation API of posts (E15-04, ADR-0169). <c>POST /api/v1/moderation/posts/{postId}/sanctions/{kind}</c> puts a
/// sanction with a reason and <c>DELETE</c> of the same address lifts it («Отменить»); each kind is behind its own right
/// of the matrix (<see cref="KindPermissions"/>). <c>POST …/purge</c> erases the post for good (admin). The reasons and
/// the journal are read by <c>GET /api/v1/moderation/reasons</c> and <c>GET /api/v1/moderation/journal</c>; nothing
/// changes the journal.
/// </summary>
public sealed class ModerationEndpoints : IApiEndpoints
{
    public const string PostNotFoundCode = "moderation.post_not_found";
    public const string PostDeletedCode = "moderation.post_deleted";
    public const string NotApplicableCode = "moderation.not_applicable";
    public const string NotInTopicCode = "moderation.not_in_topic";
    public const string AlreadyAppliedCode = "moderation.already_applied";
    public const string NotAppliedCode = "moderation.not_applied";
    public const string AccountNotFoundCode = "moderation.account_not_found";
    public const string OutrankedCode = "moderation.outranked";
    public const string BanNotAppliedCode = "moderation.ban_not_applied";
    public const string NotTopicStaffCode = "moderation.not_topic_staff";

    /// <summary>The reason of every legal block (ADR-0191): «Запрещённое законом», point 3 of the rules.</summary>
    public const string LegalBlockReason = "illegal";

    /// <summary>The right each kind of a ban needs, to put it and to lift it (E15-05, ADR-0171).</summary>
    public static IReadOnlyDictionary<string, string> BanPermissions { get; } = new Dictionary<string, string>
    {
        [RestrictionKinds.General] = Permissions.AccountsBan,
        [RestrictionKinds.Messages] = Permissions.MessagesBan,
    };

    /// <summary>The most lines of the journal one request reads.</summary>
    public const int MaxJournalLines = 200;

    /// <summary>The right each reversible sanction needs, to put it and to lift it.</summary>
    public static IReadOnlyDictionary<string, string> KindPermissions { get; } = new Dictionary<string, string>
    {
        [SanctionKinds.FeedExclusion] = Permissions.FeedsExclude,
        [SanctionKinds.TopicRemoval] = Permissions.TopicPostsRemove,
        [SanctionKinds.Unpublishing] = Permissions.PostsUnpublish,
        [SanctionKinds.Deletion] = Permissions.PostsDelete,
    };

    public void MapV1(IEndpointRouteBuilder v1)
    {
        var moderation = v1.MapGroup("/moderation").WithTags("Moderation")
            .AllowedWhileRestricted("Moderation is a moderator's act: a ban does not take moderation rights away.");
        // A topic moderator gives a reason too (E11-09, ADR-0186): the list is open to any signed-in account.
        moderation.MapGet("/reasons", () => TypedResults.Ok(SanctionReasons.All))
            .RequireAuthorization()
            .Produces<SanctionReason[]>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithName("ListSanctionReasons")
            .WithSummary("Lists the reasons a moderator gives with a sanction");
        moderation.MapGet("/posts/{postId:guid}/sanctions", HoldingAsync)
            .RequireAuthorization(Permissions.Policy(Permissions.ReportsHandle))
            .Produces<SanctionView[]>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithName("ListPostSanctions")
            .WithSummary("Lists the sanctions that hold on a post");
        foreach (var (kind, permission) in KindPermissions)
        {
            var name = string.Concat(kind.Split('_').Select(w => char.ToUpperInvariant(w[0]) + w[1..]));
            // A right of a topic moderator (E11-09, ADR-0186) is checked by TopicAccess against the post's topic.
            var topicScoped = Permissions.All.Single(p => p.Name == permission).TopicScoped;
            string[] policies = topicScoped ? [] : [Permissions.Policy(permission)];
            moderation.MapPost($"/posts/{{postId:guid}}/sanctions/{kind}", async (
                    Guid postId, SanctionRequest request, ClaimsPrincipal user, PostSanctions sanctions,
                    TopicAccess access, CancellationToken ct) =>
                    topicScoped && !await access.AllowsAsync(user, permission, postId, lifting: false, ct)
                        ? NotTopicStaff()
                        : await PutAsync(postId, kind, request, user, sanctions, ct))
                .RequireAuthorization(policies)
                .Produces<SanctionView>(StatusCodes.Status201Created)
                .ProducesValidationProblem()
                .ProducesProblem(StatusCodes.Status401Unauthorized)
                .ProducesProblem(StatusCodes.Status403Forbidden)
                .ProducesProblem(StatusCodes.Status404NotFound)
                .ProducesProblem(StatusCodes.Status409Conflict)
                .WithName($"Put{name}Sanction")
                .WithSummary($"Puts the sanction {kind} on a post with a reason and tells the author");
            moderation.MapDelete($"/posts/{{postId:guid}}/sanctions/{kind}", async (
                    Guid postId, ClaimsPrincipal user, PostSanctions sanctions, TopicAccess access,
                    CancellationToken ct) =>
                    topicScoped && !await access.AllowsAsync(user, permission, postId, lifting: true, ct)
                        ? NotTopicStaff()
                        : await LiftAsync(postId, kind, user, sanctions, ct))
                .RequireAuthorization(policies)
                .Produces(StatusCodes.Status204NoContent)
                .ProducesProblem(StatusCodes.Status401Unauthorized)
                .ProducesProblem(StatusCodes.Status403Forbidden)
                .ProducesProblem(StatusCodes.Status404NotFound)
                .WithName($"Lift{name}Sanction")
                .WithSummary($"Lifts the sanction {kind} of a post, undoes it and tells the author");
        }

        moderation.MapPut("/posts/{postId:guid}/topic-pin", (
                Guid postId, ClaimsPrincipal user, PostSanctions sanctions, TopicAccess access, CancellationToken ct) =>
                PinAsync(postId, true, user, sanctions, access, ct))
            .RequireAuthorization()
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("PinTopicPost")
            .WithSummary("Pins a published post at the top of its topic, unpinning the previous one, and journals it");
        moderation.MapDelete("/posts/{postId:guid}/topic-pin", (
                Guid postId, ClaimsPrincipal user, PostSanctions sanctions, TopicAccess access, CancellationToken ct) =>
                PinAsync(postId, false, user, sanctions, access, ct))
            .RequireAuthorization()
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("UnpinTopicPost")
            .WithSummary("Takes the pin off a post at the top of its topic and journals it");
        // The editorial staff (E07-14, ADR-0194): the mark «материал редакции» and the pin on the main feeds.
        foreach (var (path, permission, on, name, summary) in _editorialRoutes)
        {
            var route = on
                ? moderation.MapPut(path, (Guid postId, ClaimsPrincipal user, PostSanctions sanctions, CancellationToken ct) =>
                    EditorialAsync(path, postId, true, user, sanctions, ct))
                : moderation.MapDelete(path, (Guid postId, ClaimsPrincipal user, PostSanctions sanctions, CancellationToken ct) =>
                    EditorialAsync(path, postId, false, user, sanctions, ct));
            route.RequireAuthorization(Permissions.Policy(permission))
                .Produces(StatusCodes.Status204NoContent)
                .ProducesProblem(StatusCodes.Status401Unauthorized)
                .ProducesProblem(StatusCodes.Status403Forbidden)
                .ProducesProblem(StatusCodes.Status404NotFound)
                .ProducesProblem(StatusCodes.Status409Conflict)
                .WithName(name)
                .WithSummary(summary);
        }

        moderation.MapGet("/editorial", async (IPostModeration posts, CancellationToken ct) =>
                TypedResults.Ok(await posts.EditorialAsync(EditorialListLimit, ct)))
            .RequireAuthorization(Permissions.Policy(Permissions.EditorialPublish))
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithName("GetEditorialPosts")
            .WithSummary(
                "The post pinned on the main feeds, then the materials of the platform, newest mark first (at most 200)");
        // The moderation warning over a post (E15-06, ADR-0198): put or changed, taken off, and the list of warned posts.
        moderation.MapPut(_warningPath, WarnAsync)
            .RequireAuthorization(Permissions.Policy(Permissions.PostsWarn))
            .Produces(StatusCodes.Status204NoContent)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("WarnPost")
            .WithSummary("Puts a moderation warning with an explanation over a post, or changes its text, and journals it");
        moderation.MapDelete(_warningPath, async (
                Guid postId, ClaimsPrincipal user, PostSanctions sanctions, CancellationToken ct) =>
                Answer(await sanctions.WarnAsync(postId, null, AccountOf(user), ct)))
            .RequireAuthorization(Permissions.Policy(Permissions.PostsWarn))
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("UnwarnPost")
            .WithSummary("Takes the moderation warning off a post and journals it");
        moderation.MapGet("/warnings", async (IPostModeration posts, CancellationToken ct) =>
                TypedResults.Ok(await posts.WarnedAsync(WarningListLimit, ct)))
            .RequireAuthorization(Permissions.Policy(Permissions.PostsWarn))
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithName("GetWarnedPosts")
            .WithSummary("The posts under a moderation warning, newest warning first (at most 200)");
        moderation.MapPost("/posts/{postId:guid}/purge", PurgeAsync)
            .RequireAuthorization(Permissions.Policy(Permissions.PostsPurge))
            .Produces(StatusCodes.Status204NoContent)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("PurgePost")
            .WithSummary("Erases a post for good, with a reason; it cannot be undone");
        moderation.MapPost("/posts/{postId:guid}/legal-block", LegalBlockAsync)
            .RequireAuthorization(Permissions.Policy(Permissions.PostsLegalBlock))
            .Produces<SanctionView>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("PutLegalBlock")
            .WithSummary(
                "Blocks a post on a request of an authority with its ground: the post answers 451 to everyone, the ground "
                + "goes to the journal and the author is told");
        moderation.MapDelete("/posts/{postId:guid}/legal-block", (
                Guid postId, ClaimsPrincipal user, PostSanctions sanctions, CancellationToken ct) =>
                LiftAsync(postId, SanctionKinds.LegalBlock, user, sanctions, ct))
            .RequireAuthorization(Permissions.Policy(Permissions.PostsLegalBlock))
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("LiftLegalBlock")
            .WithSummary("Lifts the block of a post on a request of an authority and tells the author");
        moderation.MapGet("/legal-blocks", async (int? limit, PostSanctions sanctions, CancellationToken ct) =>
                TypedResults.Ok((await sanctions.LegalBlocksAsync(
                    Math.Clamp(limit ?? MaxJournalLines, 1, MaxJournalLines), ct)).Select(View).ToList()))
            .RequireAuthorization(Permissions.Policy(Permissions.PostsLegalBlock))
            .Produces<SanctionView[]>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithName("ListLegalBlocks")
            .WithSummary("Lists the posts blocked on a request of an authority, newest first, with their ground");
        moderation.MapGet("/journal", JournalAsync)
            .RequireAuthorization(Permissions.Policy(Permissions.AuditRead))
            .Produces<JournalEntryView[]>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithName("ListModerationJournal")
            .WithSummary(
                "Lists the lines of the journal of the moderators' actions, newest first, filtered by post, account, topic, "
                + "actor, action, kind and period; a page older than the line 'before'");
        MapBans(moderation);
        AntispamEndpoints.Map(moderation);
    }

    /// <summary>
    /// The problems of a ban: those of <see cref="Problems(SanctionRequest?)"/> and a term in the future. Empty when it
    /// is fine.
    /// </summary>
    public static Dictionary<string, string[]> Problems(BanRequest? request, DateTimeOffset now)
    {
        var problems = Problems(new SanctionRequest(request?.Reason, request?.Note));
        if (request?.Until is { } until && until <= now)
        {
            problems["until"] = ["Срок бана должен быть в будущем."];
        }

        return problems;
    }

    // The bans of accounts (E15-05, ADR-0171) and the account's own restrictions for the site's banner.
    private static void MapBans(RouteGroupBuilder moderation)
    {
        moderation.MapGet("/me/restrictions", OwnRestrictionsAsync)
            .RequireAuthorization()
            .Produces<AccountRestriction[]>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("ListOwnRestrictions")
            .WithSummary("Lists the bans that hold on the signed-in account, with their terms and reasons");
        moderation.MapGet("/accounts/{accountId:guid}/bans", BansAsync)
            .RequireAuthorization(Permissions.Policy(Permissions.AccountsBan))
            .Produces<BanView[]>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithName("ListAccountBans")
            .WithSummary("Lists the bans that hold on an account");
        foreach (var (kind, permission) in BanPermissions)
        {
            var name = char.ToUpperInvariant(kind[0]) + kind[1..];
            moderation.MapPut($"/accounts/{{accountId:guid}}/bans/{kind}", (
                    Guid accountId, BanRequest request, ClaimsPrincipal user, AccountBans bans, TimeProvider time,
                    CancellationToken ct) => BanAsync(accountId, kind, request, user, bans, time, ct))
                .RequireAuthorization(Permissions.Policy(permission))
                .Produces<BanView>()
                .ProducesValidationProblem()
                .ProducesProblem(StatusCodes.Status401Unauthorized)
                .ProducesProblem(StatusCodes.Status403Forbidden)
                .ProducesProblem(StatusCodes.Status404NotFound)
                .ProducesProblem(StatusCodes.Status409Conflict)
                .WithName($"Put{name}Ban")
                .WithSummary($"Bans an account ({kind}) for a term or for good, with a reason, and tells it");
            moderation.MapDelete($"/accounts/{{accountId:guid}}/bans/{kind}", (
                    Guid accountId, ClaimsPrincipal user, AccountBans bans, CancellationToken ct) =>
                    UnbanAsync(accountId, kind, user, bans, ct))
                .RequireAuthorization(Permissions.Policy(permission))
                .Produces(StatusCodes.Status204NoContent)
                .ProducesProblem(StatusCodes.Status401Unauthorized)
                .ProducesProblem(StatusCodes.Status403Forbidden)
                .ProducesProblem(StatusCodes.Status404NotFound)
                .WithName($"Lift{name}Ban")
                .WithSummary($"Lifts the ban {kind} of an account before its term and tells it");
        }
    }

    private static async Task<IResult> OwnRestrictionsAsync(
        ClaimsPrincipal user, IAccountRestrictions restrictions, CancellationToken ct) =>
        TypedResults.Ok(await restrictions.HoldingAsync(AccountOf(user), ct));

    private static async Task<IResult> BansAsync(Guid accountId, AccountBans bans, CancellationToken ct) =>
        TypedResults.Ok((await bans.HoldingAsync(accountId, ct)).Select(View).ToList());

    private static async Task<IResult> BanAsync(
        Guid accountId, string kind, BanRequest request, ClaimsPrincipal user, AccountBans bans, TimeProvider time,
        CancellationToken ct)
    {
        if (Problems(request, time.GetUtcNow()) is { Count: > 0 } problems)
        {
            return ApiProblems.Validation(problems);
        }

        var (outcome, ban) = await bans.PutAsync(
            accountId, kind, request.Until, request.Reason!, NoteOf(new SanctionRequest(null, request.Note)),
            AccountOf(user), ct);
        return outcome == BanOutcome.Done ? TypedResults.Ok(View(ban!)) : Answer(outcome);
    }

    private static async Task<IResult> UnbanAsync(
        Guid accountId, string kind, ClaimsPrincipal user, AccountBans bans, CancellationToken ct) =>
        Answer(await bans.LiftAsync(accountId, kind, AccountOf(user), ct));

    internal static BanView View(Ban b) =>
        new(b.Id, b.AccountId, b.Kind, b.Until, b.Reason, b.Note, b.AppliedBy, b.AppliedAt);

    private static IResult Answer(BanOutcome outcome) => outcome switch
    {
        BanOutcome.Done => TypedResults.NoContent(),
        BanOutcome.AccountNotFound => ApiProblems.NotFound(AccountNotFoundCode, "There is no such account."),
        BanOutcome.Outranked => ApiProblems.Forbidden(
            OutrankedCode, "Only an account of a lower role than yours is banned or unbanned by you."),
        BanOutcome.NotApplied => ApiProblems.NotFound(BanNotAppliedCode, "No such ban holds on the account."),
        _ => ApiProblems.Conflict(AlreadyAppliedCode, "The ban was changed by someone else at the same time."),
    };

    /// <summary>
    /// The problems of <paramref name="request"/>: a known reason, a note of at most 1000 characters, and a note with
    /// the reason <c>other</c>. Empty when it is fine.
    /// </summary>
    public static Dictionary<string, string[]> Problems(SanctionRequest? request)
    {
        var problems = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (SanctionReasons.Find(request?.Reason) is not { } reason)
        {
            problems["reason"] = ["Выберите причину из справочника."];
            return problems;
        }

        var note = NoteOf(request);
        if (note?.Length > ModerationDbContext.NoteMaxLength)
        {
            problems["note"] = [$"Не длиннее {ModerationDbContext.NoteMaxLength} символов."];
        }
        else if (reason.Code == SanctionReasons.Other && note is null)
        {
            problems["note"] = ["С причиной «Другое» напишите, в чём дело."];
        }

        return problems;
    }

    /// <summary>
    /// The problems of a legal block (ADR-0191): who asked and the document are required and of limited length, the note
    /// too. Empty when it is fine.
    /// </summary>
    public static Dictionary<string, string[]> LegalBlockProblems(LegalBlockRequest? request)
    {
        var problems = new Dictionary<string, string[]>(StringComparer.Ordinal);
        Require("authority", request?.Authority, ModerationDbContext.AuthorityMaxLength, "Укажите, кто требует.");
        Require("document", request?.Document, ModerationDbContext.DocumentMaxLength, "Укажите документ требования.");
        if (request?.Note?.Trim().Length > ModerationDbContext.NoteMaxLength)
        {
            problems["note"] = [$"Не длиннее {ModerationDbContext.NoteMaxLength} символов."];
        }

        return problems;

        void Require(string field, string? value, int max, string missing)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                problems[field] = [missing];
            }
            else if (value.Trim().Length > max)
            {
                problems[field] = [$"Не длиннее {max} символов."];
            }
        }
    }

    private static async Task<IResult> LegalBlockAsync(
        Guid postId, LegalBlockRequest request, ClaimsPrincipal user, PostSanctions sanctions, CancellationToken ct)
    {
        if (LegalBlockProblems(request) is { Count: > 0 } problems)
        {
            return ApiProblems.Validation(problems);
        }

        var (outcome, sanction) = await sanctions.PutAsync(
            postId,
            SanctionKinds.LegalBlock,
            LegalBlockReason,
            NoteOf(new SanctionRequest(null, request.Note)),
            AccountOf(user),
            ct,
            new LegalGround(request.Authority!.Trim(), request.Document!.Trim()));
        return outcome == SanctionOutcome.Done
            ? TypedResults.Created($"/api/v1/moderation/posts/{postId}/legal-block", View(sanction!))
            : Answer(outcome);
    }

    internal static string? NoteOf(SanctionRequest? request) =>
        string.IsNullOrWhiteSpace(request?.Note) ? null : request.Note.Trim();

    private static async Task<IResult> HoldingAsync(Guid postId, PostSanctions sanctions, CancellationToken ct) =>
        TypedResults.Ok((await sanctions.HoldingAsync(postId, ct)).Select(View).ToList());

    private static async Task<IResult> PutAsync(
        Guid postId, string kind, SanctionRequest request, ClaimsPrincipal user, PostSanctions sanctions,
        CancellationToken ct)
    {
        if (Problems(request) is { Count: > 0 } problems)
        {
            return ApiProblems.Validation(problems);
        }

        var (outcome, sanction) = await sanctions.PutAsync(
            postId, kind, request.Reason!, NoteOf(request), AccountOf(user), ct);
        return outcome == SanctionOutcome.Done
            ? TypedResults.Created($"/api/v1/moderation/posts/{postId}/sanctions", View(sanction!))
            : Answer(outcome);
    }

    private static async Task<IResult> LiftAsync(
        Guid postId, string kind, ClaimsPrincipal user, PostSanctions sanctions, CancellationToken ct) =>
        Answer(await sanctions.LiftAsync(postId, kind, AccountOf(user), ct));

    // A topic moderator pins a post in their topic (E11-09, ADR-0186); a platform moderator in any topic.
    private static async Task<IResult> PinAsync(
        Guid postId, bool pinned, ClaimsPrincipal user, PostSanctions sanctions, TopicAccess access,
        CancellationToken ct) =>
        await access.AllowsAsync(user, Permissions.TopicPostsPin, postId, lifting: false, ct)
            ? Answer(await sanctions.PinInTopicAsync(postId, pinned, AccountOf(user), ct))
            : NotTopicStaff();

    /// <summary>How many materials of the platform the editorial list gives at most.</summary>
    public const int EditorialListLimit = 200;

    /// <summary>How many posts under a warning the moderators' list gives at most.</summary>
    public const int WarningListLimit = 200;

    private const string _warningPath = "/posts/{postId:guid}/warning";

    /// <summary>
    /// The problems of a warning's text (E15-06, ADR-0198): required, at most
    /// <see cref="ModerationWarnings.MaxLength"/> characters once trimmed. Empty when it is fine.
    /// </summary>
    public static Dictionary<string, string[]> WarningProblems(WarningRequest? request)
    {
        var problems = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var text = request?.Text?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            problems["text"] = ["Напишите пояснение."];
        }
        else if (text.Length > ModerationWarnings.MaxLength)
        {
            problems["text"] = [$"Не длиннее {ModerationWarnings.MaxLength} символов."];
        }

        return problems;
    }

    private static async Task<IResult> WarnAsync(
        Guid postId, WarningRequest request, ClaimsPrincipal user, PostSanctions sanctions, CancellationToken ct) =>
        WarningProblems(request) is { Count: > 0 } problems
            ? ApiProblems.Validation(problems)
            : Answer(await sanctions.WarnAsync(postId, request.Text!.Trim(), AccountOf(user), ct));

    private const string _editorialPath = "/posts/{postId:guid}/editorial";
    private const string _homePinPath = "/posts/{postId:guid}/home-pin";

    private static readonly (string Path, string Permission, bool On, string Name, string Summary)[] _editorialRoutes =
    [
        (_editorialPath, Permissions.EditorialPublish, true, "MarkEditorialPost",
            "Marks a post a material of the platform and journals it"),
        (_editorialPath, Permissions.EditorialPublish, false, "UnmarkEditorialPost",
            "Takes the mark of a material of the platform off a post and journals it"),
        (_homePinPath, Permissions.HomePin, true, "PinHomePost",
            "Pins a published post at the top of the main feeds, unpinning the previous one, and journals it"),
        (_homePinPath, Permissions.HomePin, false, "UnpinHomePost",
            "Takes the pin on the main feeds off a post and journals it"),
    ];

    private static async Task<IResult> EditorialAsync(
        string path, Guid postId, bool on, ClaimsPrincipal user, PostSanctions sanctions, CancellationToken ct) =>
        Answer(path == _editorialPath
            ? await sanctions.MarkEditorialAsync(postId, on, AccountOf(user), ct)
            : await sanctions.PinOnHomeAsync(postId, on, AccountOf(user), ct));

    private static IResult NotTopicStaff() => ApiProblems.Forbidden(
        NotTopicStaffCode, "Only a moderator of the post's topic, or of the platform, does this.");

    private static async Task<IResult> PurgeAsync(
        Guid postId, SanctionRequest request, ClaimsPrincipal user, PostSanctions sanctions, CancellationToken ct)
    {
        if (Problems(request) is { Count: > 0 } problems)
        {
            return ApiProblems.Validation(problems);
        }

        return Answer(await sanctions.PurgeAsync(postId, request.Reason!, NoteOf(request), AccountOf(user), ct));
    }

    private static async Task<IResult> JournalAsync(
        Guid? postId,
        Guid? accountId,
        Guid? topicId,
        Guid? actorId,
        string? action,
        string? kind,
        DateTimeOffset? from,
        DateTimeOffset? to,
        long? before,
        int? limit,
        PostSanctions sanctions,
        CancellationToken ct)
    {
        var (filter, problems) = JournalSearch.Parse(
            postId, accountId, topicId, actorId, action, kind, from, to, before, limit);
        if (filter is null)
        {
            return ApiProblems.Validation(problems);
        }

        return TypedResults.Ok((await sanctions.JournalAsync(filter, ct)).Select(View).ToList());
    }

    internal static JournalEntryView View(JournalEntry e) => new(
        e.Id,
        e.At,
        e.ActorAccountId,
        JournalSearch.NameOf(e.Action),
        e.Kind,
        e.PostId,
        e.AuthorAccountId,
        e.Reason,
        e.Note,
        e.SanctionId,
        e.Until,
        e.TopicId,
        e.Authority,
        e.Document,
        e.CommentId);

    private static SanctionView View(Sanction s) =>
        new(s.Id, s.PostId, s.Kind, s.Reason, s.Note, s.AppliedBy, s.AppliedAt, s.FromBlogId, s.Authority, s.Document);

    private static IResult Answer(SanctionOutcome outcome) => outcome switch
    {
        SanctionOutcome.Done => TypedResults.NoContent(),
        SanctionOutcome.PostNotFound => ApiProblems.NotFound(PostNotFoundCode, "There is no such post."),
        SanctionOutcome.NotApplied => ApiProblems.NotFound(NotAppliedCode, "No such sanction holds on the post."),
        SanctionOutcome.PostDeleted => ApiProblems.Conflict(PostDeletedCode, "The post is deleted."),
        SanctionOutcome.NotInTopic => ApiProblems.Conflict(NotInTopicCode, "The post is not in a topic."),
        SanctionOutcome.AlreadyApplied => ApiProblems.Conflict(
            AlreadyAppliedCode, "The sanction already holds on the post."),
        _ => ApiProblems.Conflict(NotApplicableCode, "The sanction does not apply to the post as it is."),
    };

    // The policy let only a signed-in account with the right through.
    internal static Guid AccountOf(ClaimsPrincipal user) =>
        Guid.Parse((user.FindFirst("sub") ?? user.FindFirst(ClaimTypes.NameIdentifier))!.Value);
}
