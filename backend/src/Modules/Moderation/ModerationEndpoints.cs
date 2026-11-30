using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Platform.Http;
using Platform.Http.Problems;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Moderation.Contracts;

namespace Platform.Modules.Moderation;

/// <summary>What a moderator gives with a sanction: the reason's code and, if they like, words to the author.</summary>
/// <param name="Reason">A code of <c>GET /api/v1/moderation/reasons</c>.</param>
/// <param name="Note">Up to 1000 characters; required with the reason <c>other</c>.</param>
public sealed record SanctionRequest(string? Reason, string? Note);

/// <summary>A sanction that holds on a post.</summary>
/// <param name="Id">The sanction.</param>
/// <param name="PostId">The post.</param>
/// <param name="Kind"><c>feed_exclusion</c>, <c>topic_removal</c>, <c>unpublishing</c> or <c>deletion</c>.</param>
/// <param name="Reason">The reason's code.</param>
/// <param name="Note">The moderator's words to the author; <c>null</c> without any.</param>
/// <param name="AppliedBy">The moderator who put it.</param>
/// <param name="AppliedAt">When it was put.</param>
/// <param name="FromBlogId">For <c>topic_removal</c>, the topic the post was removed from.</param>
public sealed record SanctionView(
    Guid Id,
    Guid PostId,
    string Kind,
    string Reason,
    string? Note,
    Guid AppliedBy,
    DateTimeOffset AppliedAt,
    Guid? FromBlogId);

/// <summary>A line of the journal of the moderators' actions, newest first.</summary>
/// <param name="Id">The number of the line in the order of writing.</param>
/// <param name="At">When the action happened.</param>
/// <param name="ActorAccountId">The moderator or admin who acted.</param>
/// <param name="Action"><c>applied</c> or <c>lifted</c>.</param>
/// <param name="Kind">The sanction: one of the kinds of a sanction, or <c>purge</c>.</param>
/// <param name="PostId">The post.</param>
/// <param name="AuthorAccountId">The post's author.</param>
/// <param name="Reason">The reason's code; <c>null</c> for a lift.</param>
/// <param name="Note">The moderator's words; <c>null</c> without any.</param>
/// <param name="SanctionId">The sanction; <c>null</c> for a purge.</param>
public sealed record JournalEntryView(
    long Id,
    DateTimeOffset At,
    Guid ActorAccountId,
    string Action,
    string Kind,
    Guid PostId,
    Guid AuthorAccountId,
    string? Reason,
    string? Note,
    Guid? SanctionId);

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
        var moderation = v1.MapGroup("/moderation").WithTags("Moderation");
        moderation.MapGet("/reasons", () => TypedResults.Ok(SanctionReasons.All))
            .RequireAuthorization(Permissions.Policy(Permissions.ReportsHandle))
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
            moderation.MapPost($"/posts/{{postId:guid}}/sanctions/{kind}", (
                    Guid postId, SanctionRequest request, ClaimsPrincipal user, PostSanctions sanctions,
                    CancellationToken ct) => PutAsync(postId, kind, request, user, sanctions, ct))
                .RequireAuthorization(Permissions.Policy(permission))
                .Produces<SanctionView>(StatusCodes.Status201Created)
                .ProducesValidationProblem()
                .ProducesProblem(StatusCodes.Status401Unauthorized)
                .ProducesProblem(StatusCodes.Status403Forbidden)
                .ProducesProblem(StatusCodes.Status404NotFound)
                .ProducesProblem(StatusCodes.Status409Conflict)
                .WithName($"Put{name}Sanction")
                .WithSummary($"Puts the sanction {kind} on a post with a reason and tells the author");
            moderation.MapDelete($"/posts/{{postId:guid}}/sanctions/{kind}", (
                    Guid postId, ClaimsPrincipal user, PostSanctions sanctions, CancellationToken ct) =>
                    LiftAsync(postId, kind, user, sanctions, ct))
                .RequireAuthorization(Permissions.Policy(permission))
                .Produces(StatusCodes.Status204NoContent)
                .ProducesProblem(StatusCodes.Status401Unauthorized)
                .ProducesProblem(StatusCodes.Status403Forbidden)
                .ProducesProblem(StatusCodes.Status404NotFound)
                .WithName($"Lift{name}Sanction")
                .WithSummary($"Lifts the sanction {kind} of a post, undoes it and tells the author");
        }

        moderation.MapPost("/posts/{postId:guid}/purge", PurgeAsync)
            .RequireAuthorization(Permissions.Policy(Permissions.PostsPurge))
            .Produces(StatusCodes.Status204NoContent)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("PurgePost")
            .WithSummary("Erases a post for good, with a reason; it cannot be undone");
        moderation.MapGet("/journal", JournalAsync)
            .RequireAuthorization(Permissions.Policy(Permissions.AuditRead))
            .Produces<JournalEntryView[]>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithName("ListModerationJournal")
            .WithSummary("Lists the newest lines of the journal of the moderators' actions, of one post or of all");
    }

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

    private static string? NoteOf(SanctionRequest? request) =>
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
        Guid? postId, int? limit, PostSanctions sanctions, CancellationToken ct) =>
        TypedResults.Ok((await sanctions.JournalAsync(postId, limit ?? 50, ct)).Select(e => new JournalEntryView(
            e.Id,
            e.At,
            e.ActorAccountId,
            e.Action == JournalAction.Applied ? "applied" : "lifted",
            e.Kind,
            e.PostId,
            e.AuthorAccountId,
            e.Reason,
            e.Note,
            e.SanctionId)).ToList());

    private static SanctionView View(Sanction s) =>
        new(s.Id, s.PostId, s.Kind, s.Reason, s.Note, s.AppliedBy, s.AppliedAt, s.FromBlogId);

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
    private static Guid AccountOf(ClaimsPrincipal user) =>
        Guid.Parse((user.FindFirst("sub") ?? user.FindFirst(ClaimTypes.NameIdentifier))!.Value);
}
