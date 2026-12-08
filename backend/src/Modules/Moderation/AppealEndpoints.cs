using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Platform.Http;
using Platform.Http.Problems;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Moderation.Contracts;

namespace Platform.Modules.Moderation;

/// <summary>An author's appeal of a sanction of their post or of their ban (E15-21, ADR-0192).</summary>
/// <param name="Subject"><c>sanction</c> or <c>ban</c>.</param>
/// <param name="SubjectId">The sanction or the ban, from <c>GET /api/v1/moderation/appeals/mine</c>.</param>
/// <param name="Text">Why the decision is wrong: 1 to 1000 characters.</param>
public sealed record AppealRequest(string? Subject, Guid? SubjectId, string? Text);

/// <summary>A moderator's decision of an appeal (E15-21, ADR-0192); it is final.</summary>
/// <param name="Outcome"><c>upheld</c> (the decision stays) or <c>overturned</c> (it is lifted).</param>
/// <param name="Answer">Words to the author: up to 1000 characters.</param>
public sealed record AppealDecisionRequest(string? Outcome, string? Answer);

/// <summary>An appeal.</summary>
/// <param name="Id">The appeal.</param>
/// <param name="Subject"><c>sanction</c> or <c>ban</c>.</param>
/// <param name="SubjectId">The sanction or the ban appealed.</param>
/// <param name="Kind">The kind of the sanction or the ban.</param>
/// <param name="PostId">The post of a sanction; <c>null</c> for a ban.</param>
/// <param name="Reason">The code of the reason of the sanction or the ban.</param>
/// <param name="AuthorAccountId">Who appealed.</param>
/// <param name="Text">The author's words.</param>
/// <param name="FiledAt">When it was filed.</param>
/// <param name="Outcome"><c>upheld</c>, <c>overturned</c>, or <c>null</c> while it waits.</param>
/// <param name="Answer">The deciding moderator's words; <c>null</c> without any.</param>
/// <param name="DecidedAt">When it was decided; <c>null</c> while it waits.</param>
/// <param name="Note">The words of the moderator who put the sanction or the ban, for the one who decides.</param>
/// <param name="Until">The term of a ban; <c>null</c> for good and for a sanction.</param>
/// <param name="CommentId">The comment of a sanction of a comment (ADR-0225); <c>null</c> for the rest.</param>
/// <param name="CommentText">That comment's text, for the one who decides.</param>
public sealed record AppealView(
    Guid Id,
    string Subject,
    Guid SubjectId,
    string Kind,
    Guid? PostId,
    string Reason,
    Guid AuthorAccountId,
    string Text,
    DateTimeOffset FiledAt,
    string? Outcome,
    string? Answer,
    DateTimeOffset? DecidedAt,
    string? Note = null,
    DateTimeOffset? Until = null,
    Guid? CommentId = null,
    string? CommentText = null);

/// <summary>A sanction or a ban of the author that holds, with its appeal if one was filed.</summary>
/// <param name="Subject"><c>sanction</c> or <c>ban</c>.</param>
/// <param name="SubjectId">The sanction or the ban.</param>
/// <param name="Kind">Its kind.</param>
/// <param name="PostId">The post of a sanction; <c>null</c> for a ban.</param>
/// <param name="Reason">The code of the reason.</param>
/// <param name="Note">The moderator's words; <c>null</c> without any.</param>
/// <param name="Until">The term of a ban; <c>null</c> for good and for a sanction.</param>
/// <param name="AppliedAt">When it was put.</param>
/// <param name="Appeal">The appeal; <c>null</c> while none is filed, and then one may be.</param>
/// <param name="ReasonTitle">The name of the reason, as the notification gave it.</param>
/// <param name="Rule">The point of the rules of the reason; <c>null</c> for «Другое».</param>
/// <param name="CommentId">The comment of a sanction of a comment (ADR-0225); <c>null</c> for the rest.</param>
/// <param name="CommentText">That comment's text: its author sees which one it was.</param>
public sealed record AppealableView(
    string Subject,
    Guid SubjectId,
    string Kind,
    Guid? PostId,
    string Reason,
    string? Note,
    DateTimeOffset? Until,
    DateTimeOffset AppliedAt,
    AppealView? Appeal,
    string ReasonTitle,
    string? Rule,
    Guid? CommentId = null,
    string? CommentText = null);

/// <summary>
/// The appeals of moderators' decisions (E15-21, ADR-0192). The author reads the sanctions and bans that hold on them
/// (<c>GET /api/v1/moderation/appeals/mine</c>) and appeals each once (<c>POST /api/v1/moderation/appeals</c>), banned or
/// not. A moderator reads the queue (<c>GET /api/v1/moderation/appeals</c>) without the appeals of their own decisions and
/// decides (<c>POST …/{id}/decision</c>); the outcome is final and reaches the author as a notification.
/// </summary>
public sealed class AppealEndpoints : IApiEndpoints
{
    public const string NotFoundCode = "moderation.appeal_subject_not_found";
    public const string NotAppealableCode = "moderation.not_appealable";
    public const string AlreadyFiledCode = "moderation.appeal_already_filed";
    public const string AppealNotFoundCode = "moderation.appeal_not_found";
    public const string OwnDecisionCode = "moderation.appeal_own_decision";
    public const string AlreadyDecidedCode = "moderation.appeal_already_decided";

    /// <summary>The most appeals one request of the queue reads.</summary>
    public const int MaxQueue = 100;

    public void MapV1(IEndpointRouteBuilder v1)
    {
        var appeals = v1.MapGroup("/moderation/appeals").WithTags("Moderation")
            .AllowedWhileRestricted("A banned account appeals its ban: that is the point of an appeal.");
        appeals.MapGet("/mine", MineAsync)
            .RequireAuthorization()
            .Produces<AppealableView[]>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("ListOwnAppealables")
            .WithSummary("Lists the sanctions of the caller's posts and the bans of the caller that hold, with their appeals");
        appeals.MapPost(string.Empty, FileAsync)
            .RequireAuthorization()
            .Produces<AppealView>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("FileAppeal")
            .WithSummary("Appeals a sanction of the caller's post or a ban of the caller, once; a legal block is not appealed");
        appeals.MapGet(string.Empty, QueueAsync)
            .RequireAuthorization(Permissions.Policy(Permissions.ReportsHandle))
            .Produces<AppealView[]>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithName("ListAppeals")
            .WithSummary("Lists the appeals that wait, oldest first, without those of the caller's own decisions");
        appeals.MapPost("/{appealId:guid}/decision", DecideAsync)
            .RequireAuthorization(Permissions.Policy(Permissions.ReportsHandle))
            .Produces<AppealView>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("DecideAppeal")
            .WithSummary(
                "Decides an appeal for good: upheld, or overturned and lifted; the moderator who decided first does not, "
                + "and the author is told");
    }

    /// <summary>The problems of an appeal: a known subject, its id and words of 1 to 1000 characters.</summary>
    public static Dictionary<string, string[]> Problems(AppealRequest? request)
    {
        var problems = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (request?.Subject is not { } subject || !AppealSubjects.All.Contains(subject))
        {
            problems["subject"] = [$"Допустимы: {string.Join(", ", AppealSubjects.All)}."];
        }

        if (request?.SubjectId is null || request.SubjectId == Guid.Empty)
        {
            problems["subjectId"] = ["Укажите, что обжалуете."];
        }

        var text = Trimmed(request?.Text);
        if (text is null)
        {
            problems["text"] = ["Напишите, почему решение неверно."];
        }
        else if (text.Length > ModerationDbContext.NoteMaxLength)
        {
            problems["text"] = [$"Не длиннее {ModerationDbContext.NoteMaxLength} символов."];
        }

        return problems;
    }

    /// <summary>The problems of a decision: a known outcome and an answer of at most 1000 characters.</summary>
    public static Dictionary<string, string[]> Problems(AppealDecisionRequest? request)
    {
        var problems = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (request?.Outcome is not { } outcome || !AppealOutcomes.All.Contains(outcome))
        {
            problems["outcome"] = [$"Допустимы: {string.Join(", ", AppealOutcomes.All)}."];
        }

        if (Trimmed(request?.Answer)?.Length > ModerationDbContext.NoteMaxLength)
        {
            problems["answer"] = [$"Не длиннее {ModerationDbContext.NoteMaxLength} символов."];
        }

        return problems;
    }

    private static async Task<IResult> MineAsync(ClaimsPrincipal user, Appeals appeals, CancellationToken ct) =>
        TypedResults.Ok((await appeals.MineAsync(AccountOf(user), ct))
            .Select(a => new AppealableView(
                a.Subject, a.SubjectId, a.Kind, a.PostId, a.Reason, a.Note, a.Until, a.AppliedAt,
                a.Appeal is { } appeal ? View(appeal) : null,
                SanctionReasons.Find(a.Reason)?.Title ?? a.Reason,
                SanctionReasons.Find(a.Reason)?.Rule,
                a.CommentId,
                a.CommentText))
            .ToList());

    private static async Task<IResult> FileAsync(
        AppealRequest request, ClaimsPrincipal user, Appeals appeals, CancellationToken ct)
    {
        if (Problems(request) is { Count: > 0 } problems)
        {
            return ApiProblems.Validation(problems);
        }

        var (outcome, appeal) = await appeals.FileAsync(
            AccountOf(user), request.Subject!, request.SubjectId!.Value, Trimmed(request.Text)!, ct);
        return outcome == AppealOutcome.Done
            ? TypedResults.Created($"/api/v1/moderation/appeals/{appeal!.Id}", View(appeal))
            : Answer(outcome);
    }

    private static async Task<IResult> QueueAsync(
        int? limit, ClaimsPrincipal user, Appeals appeals, CancellationToken ct)
    {
        var pending = await appeals.PendingAsync(AccountOf(user), Math.Clamp(limit ?? MaxQueue, 1, MaxQueue), ct);
        var subjects = await appeals.SubjectsAsync([.. pending.Select(a => a.SubjectId)], ct);
        var texts = await appeals.CommentTextsAsync(pending.Select(a => a.CommentId), ct);
        return TypedResults.Ok(pending
            .Select(a => View(a) with { CommentText = texts.GetValueOrDefault(a.CommentId ?? Guid.Empty) })
            .Select(a => subjects.TryGetValue(a.SubjectId, out var s) ? a with { Note = s.Note, Until = s.Until } : a)
            .ToList());
    }

    private static async Task<IResult> DecideAsync(
        Guid appealId, AppealDecisionRequest request, ClaimsPrincipal user, Appeals appeals, CancellationToken ct)
    {
        if (Problems(request) is { Count: > 0 } problems)
        {
            return ApiProblems.Validation(problems);
        }

        var (outcome, appeal) = await appeals.DecideAsync(
            appealId, request.Outcome!, Trimmed(request.Answer), AccountOf(user), ct);
        return outcome == AppealOutcome.Done ? TypedResults.Ok(View(appeal!)) : Answer(outcome);
    }

    private static AppealView View(Appeal a) => new(
        a.Id, a.Subject, a.SubjectId, a.Kind, a.PostId, a.Reason, a.AuthorAccountId, a.Text, a.FiledAt, a.Outcome,
        a.Answer, a.DecidedAt, CommentId: a.CommentId);

    private static IResult Answer(AppealOutcome outcome) => outcome switch
    {
        AppealOutcome.NotFound => ApiProblems.NotFound(
            NotFoundCode, "No such sanction or ban of yours holds."),
        AppealOutcome.NotAppealable => ApiProblems.Conflict(
            NotAppealableCode, "A block on a request of an authority is not appealed to the moderators."),
        AppealOutcome.AlreadyFiled => ApiProblems.Conflict(
            AlreadyFiledCode, "The decision is already appealed: an appeal is filed once."),
        AppealOutcome.OwnDecision => ApiProblems.Forbidden(
            OwnDecisionCode, "An appeal goes to another moderator than the one who decided."),
        AppealOutcome.AlreadyDecided => ApiProblems.Conflict(
            AlreadyDecidedCode, "The appeal is already decided, and the outcome is final."),
        AppealOutcome.Outranked => ApiProblems.Forbidden(
            ModerationEndpoints.OutrankedCode, "Only an account of a lower role than yours is unbanned by you."),
        _ => ApiProblems.NotFound(AppealNotFoundCode, "There is no such appeal."),
    };

    private static string? Trimmed(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    // The policy let only a signed-in account through.
    private static Guid AccountOf(ClaimsPrincipal user) =>
        Guid.Parse((user.FindFirst("sub") ?? user.FindFirst(ClaimTypes.NameIdentifier))!.Value);
}
