using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Platform.Http;
using Platform.Http.Problems;
using Platform.Modules.Comments.Contracts;
using Platform.Modules.Moderation.Contracts;

namespace Platform.Modules.Moderation;

/// <summary>A sanction that holds on a comment (E15-04b, ADR-0225), with what it keeps from the readers.</summary>
/// <param name="Id">The sanction.</param>
/// <param name="CommentId">The comment.</param>
/// <param name="PostId">The post it is under.</param>
/// <param name="Kind">
/// <c>comment_deletion</c> (the comment alone) or <c>comment_thread_hiding</c> (with every reply under it).
/// </param>
/// <param name="Reason">The reason's code.</param>
/// <param name="ReasonTitle">The name of the reason.</param>
/// <param name="Note">The moderator's words to the author; <c>null</c> without any.</param>
/// <param name="AppliedAt">When it was put.</param>
/// <param name="AuthorAccountId">The comment's author; <c>null</c> for a guest comment.</param>
/// <param name="Text">The comment's text as plain text; empty for one of attachments alone.</param>
public sealed record CommentSanctionView(
    Guid Id,
    Guid CommentId,
    Guid PostId,
    string Kind,
    string Reason,
    string ReasonTitle,
    string? Note,
    DateTimeOffset AppliedAt,
    Guid? AuthorAccountId,
    string Text);

/// <summary>What the reader may do with the comments of a post as a moderator (E15-04b, ADR-0225).</summary>
/// <param name="Allowed">The reader may delete the post's comments and hide their threads.</param>
/// <param name="Sanctions">The sanctions that hold and that the reader may lift, newest first; none when not allowed.</param>
/// <param name="ErasesGuests">
/// The reader moderates the platform and may erase a guest comment on its author's request (E19-18, ADR-0256).
/// </param>
public sealed record PostCommentSanctionsView(
    bool Allowed, IReadOnlyList<CommentSanctionView> Sanctions, bool ErasesGuests);

/// <summary>A guest comment erased on its author's request (E19-18, ADR-0256).</summary>
/// <param name="Note">Where the request came from and how the author was recognized; required, up to 1000 characters.</param>
public sealed record GuestErasureRequest(string? Note);

/// <summary>
/// The moderation API of comments (E15-04b, ADR-0225):
/// <c>POST /api/v1/moderation/comments/{commentId}/sanctions/{kind}</c> puts <c>comment_deletion</c> or
/// <c>comment_thread_hiding</c> with a reason and <c>DELETE</c> of the same address lifts it. Both need
/// <c>topic.comments.delete</c>: a moderator of the platform everywhere, the owner and the moderators of a topic under the
/// posts of that topic (<see cref="TopicAccess"/>); they lift what the topic's staff put, not what the platform did.
/// </summary>
public sealed class CommentSanctionEndpoints : IApiEndpoints
{
    public const string CommentNotFoundCode = "moderation.comment_not_found";
    public const string CommentDeletedCode = "moderation.comment_deleted";
    public const string NotGuestCode = "moderation.comment_not_guest";
    public const string NotPlatformModeratorCode = "moderation.not_platform_moderator";

    public void MapV1(IEndpointRouteBuilder v1)
    {
        var moderation = v1.MapGroup("/moderation").WithTags("Moderation")
            .AllowedWhileRestricted("Moderation is a moderator's act: a ban does not take moderation rights away.");
        foreach (var kind in SanctionKinds.OfComments)
        {
            var name = string.Concat(kind.Split('_').Select(w => char.ToUpperInvariant(w[0]) + w[1..]));
            moderation.MapPost($"/comments/{{commentId:guid}}/sanctions/{kind}", (
                    Guid commentId, SanctionRequest request, ClaimsPrincipal user, CommentSanctions sanctions,
                    TopicAccess access, CancellationToken ct) =>
                    PutAsync(commentId, kind, request, user, sanctions, access, ct))
                .RequireAuthorization()
                .Produces<CommentSanctionView>(StatusCodes.Status201Created)
                .ProducesValidationProblem()
                .ProducesProblem(StatusCodes.Status401Unauthorized)
                .ProducesProblem(StatusCodes.Status403Forbidden)
                .ProducesProblem(StatusCodes.Status404NotFound)
                .ProducesProblem(StatusCodes.Status409Conflict)
                .WithName($"Put{name}Sanction")
                .WithSummary($"Puts the sanction {kind} on a comment with a reason and tells the author");
            moderation.MapDelete($"/comments/{{commentId:guid}}/sanctions/{kind}", (
                    Guid commentId, ClaimsPrincipal user, CommentSanctions sanctions, TopicAccess access,
                    CancellationToken ct) => LiftAsync(commentId, kind, user, sanctions, access, ct))
                .RequireAuthorization()
                .Produces(StatusCodes.Status204NoContent)
                .ProducesProblem(StatusCodes.Status401Unauthorized)
                .ProducesProblem(StatusCodes.Status403Forbidden)
                .ProducesProblem(StatusCodes.Status404NotFound)
                .WithName($"Lift{name}Sanction")
                .WithSummary($"Lifts the sanction {kind} of a comment, undoes it and tells the author");
        }

        moderation.MapPost("/comments/{commentId:guid}/guest-erasure", EraseGuestAsync)
            .RequireAuthorization()
            .Produces(StatusCodes.Status204NoContent)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("EraseGuestComment")
            .WithSummary("Erases a guest comment from Telegram for good on its author's request; a moderator of the platform only");
        moderation.MapGet("/posts/{postId:guid}/comment-sanctions", OfPostAsync)
            .RequireAuthorization()
            .Produces<PostCommentSanctionsView>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("ListPostCommentSanctions")
            .WithSummary("Whether the caller moderates the comments of a post, and the sanctions on them they may lift");
    }

    private static async Task<IResult> PutAsync(
        Guid commentId,
        string kind,
        SanctionRequest request,
        ClaimsPrincipal user,
        CommentSanctions sanctions,
        TopicAccess access,
        CancellationToken ct)
    {
        if (await sanctions.FindAsync(commentId, ct) is not { } comment)
        {
            return Answer(CommentSanctionOutcome.NotFound);
        }

        var right = await access.OnCommentsAsync(user, await sanctions.TopicOfAsync(comment.PostId, ct), ct);
        if (right == CommentRight.None)
        {
            return NotAllowed();
        }

        if (ModerationEndpoints.Problems(request) is { Count: > 0 } problems)
        {
            return ApiProblems.Validation(problems);
        }

        var (outcome, sanction) = await sanctions.PutAsync(
            comment,
            kind,
            request.Reason!,
            ModerationEndpoints.NoteOf(request),
            ModerationEndpoints.AccountOf(user),
            right == CommentRight.Topic,
            ct);
        return outcome == CommentSanctionOutcome.Done
            ? TypedResults.Created(
                $"/api/v1/moderation/posts/{comment.PostId}/comment-sanctions", View(sanction!, comment))
            : Answer(outcome);
    }

    private static async Task<IResult> LiftAsync(
        Guid commentId,
        string kind,
        ClaimsPrincipal user,
        CommentSanctions sanctions,
        TopicAccess access,
        CancellationToken ct)
    {
        var sanction = await sanctions.HoldingAsync(commentId, kind, ct);
        // The topic of the sanction, wherever the post is now; one the platform put is the platform's to lift.
        var right = await access.OnCommentsAsync(
            user, sanction is { ByTopicStaff: true } ? sanction.FromBlogId : null, ct);
        return right == CommentRight.None ? NotAllowed()
            : sanction is null ? Answer(CommentSanctionOutcome.NotApplied)
            : Answer(await sanctions.LiftAsync(sanction, ModerationEndpoints.AccountOf(user), ct));
    }

    private static async Task<IResult> EraseGuestAsync(
        Guid commentId,
        GuestErasureRequest request,
        ClaimsPrincipal user,
        CommentSanctions sanctions,
        TopicAccess access,
        CancellationToken ct)
    {
        if (await sanctions.FindAsync(commentId, ct) is not { } comment)
        {
            return Answer(CommentSanctionOutcome.NotFound);
        }

        // A request about personal data is the platform's to answer, not a topic's staff (ADR-0256).
        var right = await access.OnCommentsAsync(user, await sanctions.TopicOfAsync(comment.PostId, ct), ct);
        if (right != CommentRight.Platform)
        {
            return ApiProblems.Forbidden(
                NotPlatformModeratorCode, "Only a moderator of the platform erases a comment on its author's request.");
        }

        var note = request?.Note?.Trim();
        if (string.IsNullOrEmpty(note) || note.Length > ModerationDbContext.NoteMaxLength)
        {
            return ApiProblems.Validation(new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["note"] = [string.IsNullOrEmpty(note)
                    ? "Напишите, откуда пришёл запрос и как узнали автора."
                    : $"Не длиннее {ModerationDbContext.NoteMaxLength} символов."],
            });
        }

        return await sanctions.EraseGuestAsync(commentId, comment.PostId, note, ModerationEndpoints.AccountOf(user), ct)
            switch
        {
            GuestErasure.Erased or GuestErasure.AlreadyErased => TypedResults.NoContent(),
            GuestErasure.NotGuest => ApiProblems.Conflict(
                NotGuestCode, "Only a guest comment is erased on request; its author deletes a native one."),
            _ => Answer(CommentSanctionOutcome.NotFound),
        };
    }

    private static async Task<IResult> OfPostAsync(
        Guid postId,
        ClaimsPrincipal user,
        CommentSanctions sanctions,
        TopicAccess access,
        HttpContext http,
        CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        var topic = await sanctions.TopicOfAsync(postId, ct);
        var right = await access.OnCommentsAsync(user, topic, ct);
        return TypedResults.Ok(right == CommentRight.None
            ? new PostCommentSanctionsView(false, [], false)
            : new PostCommentSanctionsView(
                true,
                [
                    .. (await sanctions.OfPostAsync(postId, right == CommentRight.Topic ? topic : null, ct))
                        .Select(s => View(s.Sanction, s.Comment)),
                ],
                right == CommentRight.Platform));
    }

    private static CommentSanctionView View(Sanction s, ModeratedComment comment) => new(
        s.Id,
        comment.Id,
        s.PostId,
        s.Kind,
        s.Reason,
        SanctionReasons.Find(s.Reason)?.Title ?? s.Reason,
        s.Note,
        s.AppliedAt,
        comment.AuthorAccountId,
        comment.Text);

    private static IResult NotAllowed() => ApiProblems.Forbidden(
        ModerationEndpoints.NotTopicStaffCode, "Only a moderator of the post's topic, or of the platform, does this.");

    private static IResult Answer(CommentSanctionOutcome outcome) => outcome switch
    {
        CommentSanctionOutcome.Done => TypedResults.NoContent(),
        CommentSanctionOutcome.NotFound => ApiProblems.NotFound(CommentNotFoundCode, "There is no such comment."),
        CommentSanctionOutcome.NotApplied => ApiProblems.NotFound(
            ModerationEndpoints.NotAppliedCode, "No such sanction holds on the comment."),
        CommentSanctionOutcome.Deleted => ApiProblems.Conflict(CommentDeletedCode, "The comment is deleted."),
        CommentSanctionOutcome.AlreadyApplied => ApiProblems.Conflict(
            ModerationEndpoints.AlreadyAppliedCode, "The sanction already holds on the comment."),
        _ => ApiProblems.Conflict(
            ModerationEndpoints.NotApplicableCode, "The sanction does not apply to the comment as it is."),
    };
}
