using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Platform.Http;
using Platform.Http.Problems;
using Platform.Messaging;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Comments.Contracts;
using Platform.Modules.Media.Contracts;
using Platform.Modules.Moderation.Contracts;
using Platform.Modules.Posts.Contracts;
using Platform.Modules.Preferences.Contracts;
using Platform.Modules.Reactions.Contracts;
using Platform.Realtime;

namespace Platform.Modules.Comments;

/// <summary>A new comment.</summary>
/// <param name="Text">
/// The text; trimmed, from 1 to 5000 characters; may be empty when the comment has attachments (E09-10, ADR-0139).
/// </param>
/// <param name="ParentId">The comment of the same post it replies to; missing for a reply to the post.</param>
/// <param name="Attachments">
/// Up to 4 images (a GIF too) or one video, the author's own uploads, in the order shown (E09-10, ADR-0139).
/// </param>
public sealed record CommentInput(
    string? Text, Guid? ParentId = null, IReadOnlyList<CommentAttachmentInput>? Attachments = null);

/// <summary>The new text of a comment (E09-05); its attachments stay as they are (ADR-0139).</summary>
/// <param name="Text">The text; trimmed, from 1 to 5000 characters; may be empty for a comment with attachments.</param>
public sealed record CommentEditInput(string? Text);

/// <summary>The comments of the signed-in account under a post, for the actions only its author has (E09-05).</summary>
/// <param name="PostId">The post.</param>
/// <param name="Ids">The account's comments under it that are not deleted.</param>
/// <param name="Closed">
/// Why the account may not write under the post (E05-24, ADR-0150), as <see cref="CommentTreeView.Closed"/> tells it
/// for this account: the site reads the tree without the person's token, so the person's own answer comes here.
/// Besides <c>nobody</c> and <c>subscribers</c> it may say <c>blocked</c>: the post's author blocked the account
/// (ADR-0091, ADR-0166).
/// </param>
/// <param name="PostAuthor">
/// The account wrote the post (E09-12, ADR-0167): the comments under it offer «Закрепить» and «Открепить».
/// </param>
/// <param name="Held">
/// The account's comments under the post that the antispam holds for a moderator (E15-23a, ADR-0183), oldest first,
/// each with <see cref="CommentView.UnderReview"/>: the tree hides them from everyone, so the page puts them back in
/// for their author alone, marked «На проверке». Not in <paramref name="Ids"/>: a held comment is neither edited nor
/// deleted until a moderator decides.
/// </param>
public sealed record OwnCommentsView(
    Guid PostId,
    IReadOnlyList<Guid> Ids,
    string? Closed = null,
    bool PostAuthor = false,
    IReadOnlyList<CommentView>? Held = null);

/// <summary>The outside author of a guest comment.</summary>
/// <param name="Name">The name shown instead of a blog.</param>
/// <param name="Url">The profile or the message in the outside service; <c>null</c> when unknown.</param>
public sealed record GuestAuthorView(string Name, string? Url);

/// <summary>A comment (FR-COMMENT).</summary>
/// <param name="Id">The comment's identifier.</param>
/// <param name="PostId">The post it is under.</param>
/// <param name="ParentId">The comment it replies to; <c>null</c> for a reply to the post.</param>
/// <param name="Depth">Its level in the tree: 1 for a reply to the post.</param>
/// <param name="Kind"><c>native</c> (an account of the platform) or <c>guest</c> (an outside author, FR-TG-6).</param>
/// <param name="AuthorAccountId">The author of a native comment; <c>null</c> for a guest one and a deleted one.</param>
/// <param name="Guest">The author of a guest comment; <c>null</c> for a native one and a deleted one.</param>
/// <param name="Text">The text; empty for a deleted comment.</param>
/// <param name="CreatedAt">When it was written.</param>
/// <param name="EditedAt">When its author last changed the text («изменено»); <c>null</c> for a text never changed.</param>
/// <param name="EditableUntil">
/// Until when its author may change the text (ADR-0059); <c>null</c> for a guest comment and a deleted one.
/// </param>
/// <param name="Deleted">
/// Deleted by its author: the stub «Комментарий удалён» that holds the place of its replies, with no author and no text.
/// </param>
/// <param name="Replies">
/// Every reply under it at any depth, those the read left out too (ADR-0054): when it is more than the replies shown,
/// the rest come with its branch.
/// </param>
/// <param name="AuthorBlocked">
/// The signed-in reader blocked its author (E11-06, ADR-0091): the page shows it folded, with «Показать». Always
/// <c>false</c> for a guest reader.
/// </param>
/// <param name="Mentions">
/// The blogs the text mentions (E09-11, ADR-0165), keyed by the id a mention holds
/// (<c>&lt;a data-mention="&lt;blog id&gt;"&gt;&lt;/a&gt;</c> in <paramref name="Text"/>), with their names as they are
/// now; a blog that is gone is not there, and the page shows «удалённый аккаунт».
/// </param>
/// <param name="Pinned">
/// The post's author pinned it (E09-12, ADR-0167): it comes first under the post, marked «Закреплено автором».
/// </param>
/// <param name="UnderReview">
/// The antispam holds the comment for a moderator (E15-23a, ADR-0183): hidden from everyone else, it reaches only its
/// author — in the answer to writing or editing it and in <see cref="OwnCommentsView.Held"/> — marked «На проверке».
/// </param>
public sealed record CommentView(
    Guid Id,
    Guid PostId,
    Guid? ParentId,
    int Depth,
    string Kind,
    Guid? AuthorAccountId,
    GuestAuthorView? Guest,
    string Text,
    DateTimeOffset CreatedAt,
    DateTimeOffset? EditedAt,
    DateTimeOffset? EditableUntil,
    bool Deleted,
    int Replies,
    bool AuthorBlocked,
    IReadOnlyList<CommentAttachmentView> Attachments,
    IReadOnlyDictionary<Guid, CommentMentionView> Mentions,
    bool Pinned,
    bool UnderReview = false);

/// <summary>A tree or a branch of comments, in the order of the tree.</summary>
/// <param name="PostId">The post the comments are under.</param>
/// <param name="MaxDepth">The most levels of a branch: a comment at this depth takes no replies.</param>
/// <param name="Comments">
/// Depth first: a parent before its replies, older replies first. The comments under the post come in the order the
/// read asked for (<c>sort</c>); a branch is one thread and keeps the order of the tree.
/// </param>
/// <param name="Closed">
/// Why the reader may not write under the post (E05-24, ADR-0150): <c>nobody</c> — the author takes no comments,
/// <c>subscribers</c> — only from the subscribers of their blog; <c>null</c> when the reader may (or would after signing
/// in). The comments already written are shown all the same.
/// </param>
/// <param name="Authors">
/// The personal blogs of the authors of the native comments shown, each once (#367, ADR-0054): the page draws their names
/// and avatars from the answer, with no request per author. An author whose blog is missing, frozen or erased is not
/// here, and the comment is signed «Автор».
/// </param>
public sealed record CommentTreeView(
    Guid PostId,
    int MaxDepth,
    IReadOnlyList<CommentView> Comments,
    string? Closed = null,
    IReadOnlyList<CommentAuthorView>? Authors = null);

/// <summary>The author of a comment, as the comment shows it (#367, ADR-0054): the author's personal blog.</summary>
/// <param name="AccountId">The author's account, the <c>authorAccountId</c> of the comments.</param>
/// <param name="Id">The personal blog's identifier: the address of a blog without a nickname.</param>
/// <param name="Name">The blog's name; <c>null</c> until the owner sets it.</param>
/// <param name="Nickname">The short address without <c>@</c>; <c>null</c> until the owner sets it.</param>
/// <param name="AvatarSources">The avatar for every screen density, narrowest first; empty without an avatar.</param>
/// <param name="Verified">The administration marked the blog as authentic (E16-09, ADR-0259).</param>
public sealed record CommentAuthorView(
    Guid AccountId,
    Guid Id,
    string? Name,
    string? Nickname,
    IReadOnlyList<ImageSource> AvatarSources,
    bool Verified);

/// <summary>
/// Where a comment stands in its post's tree (E09-07, ADR-0107): what a link to the comment needs to read the branch
/// that holds it.
/// </summary>
/// <param name="Id">The comment.</param>
/// <param name="PostId">The post it is under.</param>
/// <param name="Depth">Its level: 1 for a reply to the post.</param>
/// <param name="Ancestors">The comments above it, root first; empty for a reply to the post.</param>
public sealed record CommentPlaceView(Guid Id, Guid PostId, int Depth, IReadOnlyList<Guid> Ancestors);

/// <summary>
/// The comments of a published post (FR-COMMENT, ADR-0048): read the whole tree or one branch, each with one query,
/// and reply to the post or to a comment; its author changes the text for a while and deletes it (E09-05, ADR-0059).
/// Writing needs a confirmed email (ADR-0020).
/// </summary>
public sealed class CommentEndpoints : IApiEndpoints
{
    public const string PostNotFoundCode = "comments.post_not_found";
    public const string CommentNotFoundCode = "comments.comment_not_found";
    public const string NotAuthorCode = "comments.not_author";
    public const string EditClosedCode = "comments.edit_closed";
    public const string BlockedCode = "comments.blocked";

    /// <summary>The post's author closed the comments to the person (E05-24, ADR-0150).</summary>
    public const string ClosedCode = "comments.closed";

    /// <summary>The post's author keeps the posts from guests (ADR-0128): so are the comments under them.</summary>
    public const string SignInRequiredCode = "comments.sign_in_required";

    public void MapV1(IEndpointRouteBuilder v1)
    {
        var underPost = v1.MapGroup("/posts/{postId:guid}/comments").WithTags("Comments");
        underPost.MapGet("/", GetTreeAsync)
            .Produces<CommentTreeView>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status451UnavailableForLegalReasons)
            .WithName("GetCommentTree")
            .ProducesValidationProblem()
            .WithSummary("The comments under a published post, popular or newest threads first, all or some levels down");
        underPost.MapPost("/", CreateAsync)
            .RequiresUnrestrictedAccount()
            .RequireAuthorization(AccountPolicies.ConfirmedEmail)
            .Produces<CommentView>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status451UnavailableForLegalReasons)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("CreateComment")
            .WithSummary("Replies to a published post or to one of its comments");
        underPost.MapGet("/mine", GetOwnAsync)
            .RequireAuthorization()
            .Produces<OwnCommentsView>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status451UnavailableForLegalReasons)
            .WithName("GetOwnComments")
            .WithSummary("The signed-in account's comments under a published post");

        var comments = v1.MapGroup("/comments").WithTags("Comments");
        comments.MapGet("/{id:guid}/branch", GetBranchAsync)
            .Produces<CommentTreeView>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status451UnavailableForLegalReasons)
            .WithName("GetCommentBranch")
            .ProducesValidationProblem()
            .WithSummary("A comment and the replies under it in the order of the tree, all or some levels down");
        comments.MapGet("/{id:guid}/place", GetPlaceAsync)
            .Produces<CommentPlaceView>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status451UnavailableForLegalReasons)
            .WithName("GetCommentPlace")
            .WithSummary("Where a comment of a published post stands in its tree: its level and the comments above it");
        comments.MapPatch("/{id:guid}", EditAsync)
            .RequiresUnrestrictedAccount()
            .RequireAuthorization(AccountPolicies.ConfirmedEmail)
            .Produces<CommentView>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status451UnavailableForLegalReasons)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("EditComment")
            .WithSummary("Changes the text of the author's own comment while the time to change it lasts");
        comments.MapDelete("/{id:guid}", DeleteAsync)
            .AllowedWhileRestricted("Deleting one's own comment cleans up.")
            .RequireAuthorization()
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status451UnavailableForLegalReasons)
            .WithName("DeleteComment")
            .WithSummary("Deletes the author's own comment: one with replies stays as the stub of its replies");
    }

    private static async Task<IResult> GetTreeAsync(
        Guid postId,
        [FromQuery] int? levels,
        [FromQuery] string? sort,
        CommentsDbContext db,
        IPostDirectory posts,
        IReactionRatings ratings,
        CommentLimits limits,
        ClaimsPrincipal user,
        IBlockList blocks,
        IMediaLibrary media,
        IBlogDirectory blogs,
        IBlogSubscriptions subscriptions,
        CancellationToken ct)
    {
        if (LevelsProblem(levels) is { } problem)
        {
            return problem;
        }

        if (SortOf(sort) is not { } order)
        {
            return ApiProblems.Validation(new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["sort"] = ["Порядок комментариев — popular или date."],
            });
        }

        if (await posts.FindPublishedAsync(postId, ct) is not { } post)
        {
            return await PostMissingAsync(posts, postId, PostNotFoundCode, ct);
        }

        if (await KeptFromGuestAsync(user, blogs, post.AuthorAccountId, ct))
        {
            return SignInRequired();
        }

        var tree = CommentTree.WithoutEmptyStubs(await CommentTree.OfPost(db, postId).ToListAsync(ct));
        var rated = order == CommentSort.Popular ? await ratings.CommentRatingsAsync([postId], ct) : null;
        var shown = CommentTree.Sorted(CommentTree.Shown(tree, 0, levels), order, rated);
        var blocked = await BlockedByReaderAsync(user, blocks, ct);
        var attachments = await AttachmentsAsync(db, media, shown, ct);
        var mentions = await MentionsAsync(blogs, shown, ct);
        var closed = await CommentPermissions.ClosedAsync(post, AccountOf(user), blogs, subscriptions, ct);
        return TypedResults.Ok(new CommentTreeView(
            postId,
            limits.MaxDepth,
            Views(shown, limits, blocked, attachments, mentions),
            closed,
            await AuthorsAsync(blogs, shown, ct)));
    }

    private static async Task<IResult> GetBranchAsync(
        Guid id,
        [FromQuery] int? levels,
        CommentsDbContext db,
        IPostDirectory posts,
        CommentLimits limits,
        ClaimsPrincipal user,
        IBlockList blocks,
        IMediaLibrary media,
        IBlogDirectory blogs,
        IBlogSubscriptions subscriptions,
        CancellationToken ct)
    {
        if (LevelsProblem(levels) is { } problem)
        {
            return problem;
        }

        var branch = CommentTree.WithoutEmptyStubs(await CommentTree.Branch(db, id).ToListAsync(ct));
        if (branch.Count == 0)
        {
            return ApiProblems.NotFound(CommentNotFoundCode);
        }

        if (await posts.FindPublishedAsync(branch[0].PostId, ct) is not { } post)
        {
            return await PostMissingAsync(posts, branch[0].PostId, CommentNotFoundCode, ct);
        }

        if (await KeptFromGuestAsync(user, blogs, post.AuthorAccountId, ct))
        {
            return SignInRequired();
        }

        var shown = CommentTree.Shown(branch, branch[0].Depth, levels);
        var blocked = await BlockedByReaderAsync(user, blocks, ct);
        var attachments = await AttachmentsAsync(db, media, shown, ct);
        var mentions = await MentionsAsync(blogs, shown, ct);
        var closed = await CommentPermissions.ClosedAsync(post, AccountOf(user), blogs, subscriptions, ct);
        return TypedResults.Ok(new CommentTreeView(
            branch[0].PostId,
            limits.MaxDepth,
            Views(shown, limits, blocked, attachments, mentions),
            closed,
            await AuthorsAsync(blogs, shown, ct)));
    }

    private static async Task<IResult> GetPlaceAsync(
        Guid id,
        CommentsDbContext db,
        IPostDirectory posts,
        ClaimsPrincipal user,
        IBlogDirectory blogs,
        CancellationToken ct)
    {
        var comment = await CommentTree.InPlace(db).AsNoTracking()
            .Where(c => c.Id == id)
            .Select(c => new { c.PostId, c.Depth, c.Path })
            .FirstOrDefaultAsync(ct);
        if (comment is null)
        {
            return ApiProblems.NotFound(CommentNotFoundCode);
        }

        if (await posts.FindPublishedAsync(comment.PostId, ct) is not { } post)
        {
            return await PostMissingAsync(posts, comment.PostId, CommentNotFoundCode, ct);
        }

        if (await KeptFromGuestAsync(user, blogs, post.AuthorAccountId, ct))
        {
            return SignInRequired();
        }

        var ancestors = CommentPath.Ancestors(comment.Path);
        return TypedResults.Ok(new CommentPlaceView(id, comment.PostId, comment.Depth, ancestors));
    }

    private static async Task<IResult> GetOwnAsync(
        Guid postId,
        ClaimsPrincipal user,
        CommentsDbContext db,
        IPostDirectory posts,
        IBlogDirectory blogs,
        IBlogSubscriptions subscriptions,
        IBlockList blocks,
        IMediaLibrary media,
        CommentLimits limits,
        CancellationToken ct)
    {
        if (AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        if (await posts.FindPublishedAsync(postId, ct) is not { } post)
        {
            return await PostMissingAsync(posts, postId, PostNotFoundCode, ct);
        }

        // The author's choice first; else a reader the author blocked is told so before writing (ADR-0091, ADR-0166).
        var closed = await CommentPermissions.ClosedAsync(post, account, blogs, subscriptions, ct)
            ?? (await blocks.IsBlockedAsync(post.AuthorAccountId, account, ct) ? CommentPermissions.Blocked : null);
        var ids = await db.Comments.AsNoTracking()
            .Where(c => c.PostId == postId && c.AuthorAccountId == account && c.DeletedAt == null)
            .OrderBy(c => c.Path)
            .Select(c => c.Id)
            .ToListAsync(ct);
        // The author's held comments, which the filter hides from every other read (ADR-0172), come back to the author
        // alone, marked (E15-23a, ADR-0183); a rejected one is deleted and stays out.
        var held = await db.Comments.IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.PostId == postId && c.AuthorAccountId == account && c.HeldAt != null
                && c.HiddenAt == null && c.DeletedAt == null)
            .OrderBy(c => c.CreatedAt)
            .ToListAsync(ct);
        List<CommentView> views = [];
        if (held.Count > 0)
        {
            var attachments = await CommentAttachments.ViewsAsync(db, media, [.. held.Select(c => c.Id)], ct);
            var mentions = await CommentMentions.ViewsAsync(blogs, held.Select(c => c.Text), ct);
            views.AddRange(held.Select(c => View(
                c, 0, limits, attachments: attachments.GetValueOrDefault(c.Id), mentions: mentions)));
        }

        return TypedResults.Ok(new OwnCommentsView(postId, ids, closed, post.AuthorAccountId == account, views));
    }

    private static async Task<IResult> EditAsync(
        Guid id,
        CommentEditInput input,
        ClaimsPrincipal user,
        CommentsDbContext db,
        IPostDirectory posts,
        CommentLimits limits,
        TimeProvider time,
        IMediaLibrary media,
        IBlogDirectory blogs,
        IBlockList blocks,
        IModuleOutbox<CommentsDbContext> outbox,
        ISpamCheck spam,
        CancellationToken ct)
    {
        if (AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        var comment = await db.Comments.SingleOrDefaultAsync(c => c.Id == id, ct);
        if (comment is null)
        {
            return ApiProblems.NotFound(CommentNotFoundCode);
        }

        if (await posts.FindPublishedAsync(comment.PostId, ct) is null)
        {
            return await PostMissingAsync(posts, comment.PostId, CommentNotFoundCode, ct);
        }

        var now = time.GetUtcNow();
        if (Refusal(CommentRules.ChangeProblem(comment, account, edit: true, now, limits.EditWindow)) is { } refused)
        {
            return refused;
        }

        var rows = await db.Attachments.AsNoTracking().Where(a => a.CommentId == id).ToListAsync(ct);
        var text = CommentRules.CleanText(input.Text);
        if (TextProblem(text, attached: rows.Count > 0) is { } problem)
        {
            return ApiProblems.Validation(new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["text"] = [problem],
            });
        }

        var mentionedBefore = CommentMentions.Notified(comment.Text);
        comment.Edit(text ?? string.Empty, now, attached: rows.Count > 0);
        var under = comment.Path + CommentPath.Separator;
        var replies = await CommentTree.InPlace(db)
            .CountAsync(c => c.PostId == comment.PostId && c.Path.StartsWith(under), ct);
        // A reply a moderator deleted or hid may come back under it (ADR-0225).
        var replied = replies > 0 || await db.Comments.IgnoreQueryFilters()
            .AnyAsync(c => c.PostId == comment.PostId && c.Path.StartsWith(under) && c.HeldAt == null, ct);
        // The antispam goes last (ADR-0172). A comment with replies is not held: a hidden node in the middle of a branch
        // breaks the tree, so a verdict «to review» refuses the edit.
        var verdict = await spam.CheckAsync(
            new SpamCheckRequest(
                SpamContentKinds.Comment, comment.Id, comment.PostId, account, comment.Text, [], MayHold: !replied),
            ct);
        if (verdict.IsRejected)
        {
            return SpamRefusal(verdict);
        }

        if (verdict.IsHeld)
        {
            comment.Hold(now);
        }

        // Only the people the edit mentions anew are told (ADR-0165), in the same change as the text; a held edit tells
        // no one.
        var added = CommentMentions.Notified(comment.Text).Except(mentionedBefore).ToList();
        if (!verdict.IsHeld
            && await CommentMentions.RecipientsAsync(blogs, blocks, account, added, ct) is { Count: > 0 } recipients)
        {
            await outbox.Publish(new CommentMentionsAdded(comment.Id, comment.PostId, account, recipients, now), ct);
        }

        // A moderator deleted or hid it while it was being changed: the change does not get around that (ADR-0225).
        if (!await db.TrySaveAsync(ct))
        {
            return ApiProblems.NotFound(CommentNotFoundCode);
        }

        var attachments = await CommentAttachments.ViewsAsync(rows, media, ct);
        var mentions = await CommentMentions.ViewsAsync(blogs, [comment.Text], ct);
        return TypedResults.Ok(View(
            comment, replies, limits, attachments: attachments.GetValueOrDefault(comment.Id), mentions: mentions));
    }

    /// <summary>
    /// The answer for comments whose post readers do not see: 451 with who asked when the post is blocked on a request of
    /// an authority, as the post itself answers (ADR-0191, #563), otherwise 404 with <paramref name="code"/>.
    /// </summary>
    internal static async Task<IResult> PostMissingAsync(
        IPostDirectory posts, Guid postId, string code, CancellationToken ct) =>
        await posts.FindLegalBlockAsync(postId, ct) is { } block
            ? ApiProblems.UnavailableForLegalReasons(PostLegalBlock.Code, block.Authority, block.Since)
            : ApiProblems.NotFound(code);

    // Whether the reader is a guest and the post's author shows the posts to signed-in readers only (ADR-0128).
    private static async Task<bool> KeptFromGuestAsync(
        ClaimsPrincipal user, IBlogDirectory blogs, Guid postAuthor, CancellationToken ct) =>
        (await HiddenPostAuthorsAsync(user, blogs, ct)).Contains(postAuthor);

    private static IResult SignInRequired() =>
        ApiProblems.Forbidden(SignInRequiredCode, "Автор показывает посты и комментарии к ним только вошедшим.");

    /// <summary>The authors whose posts the reader is not shown, being a guest (ADR-0128); empty for a signed-in reader.</summary>
    internal static async Task<IReadOnlyCollection<Guid>> HiddenPostAuthorsAsync(
        ClaimsPrincipal user, IBlogDirectory blogs, CancellationToken ct) =>
        AccountOf(user) is null ? (await blogs.GuestPrivacyAsync(ct)).AuthorsHiddenFromGuests : [];

    // The refusal of a comment the antispam rejected (ADR-0172): 422 with a neutral message.
    private static IResult SpamRefusal(SpamVerdict verdict) =>
        ApiProblems.Unprocessable(verdict.Code ?? SpamVerdict.SpamRejectedCode, verdict.Message);

    // A comment with replies stays as their stub; one without them goes, and so does every stub above it that is left
    // with no replies (ADR-0059): a stub holds the place of replies only while there are some.
    private static async Task<IResult> DeleteAsync(
        Guid id,
        ClaimsPrincipal user,
        CommentsDbContext db,
        IPostDirectory posts,
        CommentLimits limits,
        TimeProvider time,
        CancellationToken ct)
    {
        if (AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        var comment = await db.Comments.SingleOrDefaultAsync(c => c.Id == id, ct);
        if (comment is null)
        {
            return ApiProblems.NotFound(CommentNotFoundCode);
        }

        if (await posts.FindPublishedAsync(comment.PostId, ct) is null)
        {
            return await PostMissingAsync(posts, comment.PostId, CommentNotFoundCode, ct);
        }

        var now = time.GetUtcNow();
        if (Refusal(CommentRules.ChangeProblem(comment, account, edit: false, now, limits.EditWindow)) is { } refused)
        {
            return refused;
        }

        // Its thread holds every comment the deletion may touch: the stubs above it and the replies under it.
        var thread = await CommentTree.ThreadAsync(db, comment, ct);
        db.Comments.RemoveRange(CommentTree.Delete(thread, comment.Id, now));
        // A stub keeps no attachments (ADR-0139); a removed comment takes its own with it (the foreign key cascades).
        if (comment.IsDeleted)
        {
            db.Attachments.RemoveRange(await db.Attachments.Where(a => a.CommentId == comment.Id).ToListAsync(ct));
        }

        return await db.TrySaveAsync(ct) ? TypedResults.NoContent() : ApiProblems.NotFound(CommentNotFoundCode);
    }

    private static async Task<IResult> CreateAsync(
        Guid postId,
        CommentInput input,
        ClaimsPrincipal user,
        CommentsDbContext db,
        IModuleOutbox<CommentsDbContext> outbox,
        IPostDirectory posts,
        CommentLimits limits,
        TimeProvider time,
        IBlockList blocks,
        IRealtimePublisher realtime,
        ILogger<CommentEndpoints> logger,
        IMediaLibrary media,
        IBlogDirectory blogs,
        IBlogSubscriptions subscriptions,
        ISpamCheck spam,
        CancellationToken ct)
    {
        if (AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        if (await posts.FindPublishedAsync(postId, ct) is not { } post)
        {
            return await PostMissingAsync(posts, postId, PostNotFoundCode, ct);
        }

        // The author chose who may write under the post (ADR-0150): a reply is a comment all the same.
        if (await CommentPermissions.ClosedAsync(post, account, blogs, subscriptions, ct) is { } closed)
        {
            return ApiProblems.Forbidden(
                ClosedCode,
                closed == CommentPermissions.Nobody
                    ? "Автор закрыл комментарии к посту."
                    : "Комментировать пост могут только подписчики автора.");
        }

        // The attachments are the author's own uploads, within the limits (E09-10, ADR-0139).
        var (errors, kept) = await CommentAttachments.CheckAsync(input.Attachments ?? [], account, media, ct);
        var attached = (input.Attachments?.Count ?? 0) > 0;
        var text = CommentRules.CleanText(input.Text);
        if (TextProblem(text, attached) is { } textProblem)
        {
            errors["text"] = [textProblem];
        }

        Comment? parent = null;
        if (input.ParentId is { } parentId)
        {
            parent = await db.Comments.AsNoTracking()
                .SingleOrDefaultAsync(c => c.Id == parentId && c.PostId == postId, ct);
            if ((parent is null ? "Под этим постом нет такого комментария." : CommentRules.ReplyProblem(parent, limits.MaxDepth))
                is { } refused)
            {
                errors["parentId"] = [refused];
            }
        }

        if (errors.Count > 0)
        {
            return ApiProblems.Validation(errors);
        }

        // A blocked account writes neither under the post of the one who blocked it nor in reply to their comment
        // (E11-06, ADR-0091).
        if (await blocks.IsBlockedAsync(post.AuthorAccountId, account, ct)
            || (parent?.AuthorAccountId is { } addressee && !parent.IsDeleted
                && await blocks.IsBlockedAsync(addressee, account, ct)))
        {
            return ApiProblems.Forbidden(BlockedCode, "Автор заблокировал вас: отвечать ему нельзя.");
        }

        var comment = Comment.CreateNative(account, postId, parent, text ?? string.Empty, time.GetUtcNow(), attached);
        // The antispam goes last (ADR-0172): a rejected comment is not written; a held one is written hidden and
        // announced only when a moderator approves it.
        var verdict = await spam.CheckAsync(
            new SpamCheckRequest(SpamContentKinds.Comment, comment.Id, postId, account, comment.Text, []), ct);
        if (verdict.IsRejected)
        {
            return SpamRefusal(verdict);
        }

        if (verdict.IsHeld)
        {
            comment.Hold(comment.CreatedAt);
        }

        db.Comments.Add(comment);
        var rows = CommentAttachments.Rows(comment.Id, kept).ToList();
        db.Attachments.AddRange(rows);
        // The people the text mentions are told with the rest (ADR-0165), the reply's addressee and the post's
        // author once each: the rule of the event keeps the first reason.
        var mentioned = await CommentMentions.RecipientsAsync(
            blogs, blocks, account, CommentMentions.Notified(comment.Text), ct);
        // The comment and its event are one change (ADR-0092): the notifications of the people it concerns follow it.
        if (!verdict.IsHeld)
        {
            await outbox.Publish(
                new CommentPosted(
                    comment.Id,
                    postId,
                    post.AuthorAccountId,
                    account,
                    parent?.Id,
                    parent?.AuthorAccountId,
                    mentioned,
                    comment.CreatedAt),
                ct);
        }

        // The comment replied to is held in place while the reply is written: a moderator hiding its thread at the same
        // time either waits and hides the reply too, or is first and the reply has nowhere to go (ADR-0225).
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            if (parent is not null && !await CommentModeration.HoldInPlaceAsync(db, parent.Id, ct))
            {
                return ApiProblems.Validation(new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["parentId"] = ["Под этим постом нет такого комментария."],
                });
            }

            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }

        // Those reading the post learn of it once it is kept (ADR-0112); of a held one, not before it is approved.
        if (!verdict.IsHeld)
        {
            await CommentEvents.PublishPostedAsync(realtime, logger, comment, ct);
        }
        var attachments = await CommentAttachments.ViewsAsync(rows, media, ct);
        var mentions = await CommentMentions.ViewsAsync(blogs, [comment.Text], ct);
        return TypedResults.Created(
            $"/api/v1/comments/{comment.Id}/branch",
            View(comment, replies: 0, limits, attachments: attachments.GetValueOrDefault(comment.Id), mentions: mentions));
    }

    // A comment with attachments may go without text (ADR-0139).
    private static string? TextProblem(string? text, bool attached) =>
        text is null ? attached ? null : "Напишите текст комментария."
        : text.Length > CommentRules.MaxTextLength ? $"Комментарий не длиннее {CommentRules.MaxTextLength} символов."
        : null;

    private static IResult? Refusal(CommentChange change) => change switch
    {
        CommentChange.NotFound => ApiProblems.NotFound(CommentNotFoundCode),
        CommentChange.NotAuthor => ApiProblems.Forbidden(NotAuthorCode, "Менять и удалять комментарий может только автор."),
        CommentChange.EditClosed => ApiProblems.Forbidden(
            EditClosedCode, "Время на правку вышло: комментарий можно только удалить."),
        _ => null,
    };

    // A read may stop some levels down (ADR-0054); any other number is refused rather than read as the whole tree.
    private static IResult? LevelsProblem(int? levels) =>
        levels is null or (>= 1 and <= CommentsSettings.MaxDepthLimit)
            ? null
            : ApiProblems.Validation(new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["levels"] = [$"Число уровней — от 1 до {CommentsSettings.MaxDepthLimit}."],
            });

    // «Популярные» unless the read asks for «По дате» (ADR-0058); any other word is refused, not read as the default.
    private static CommentSort? SortOf(string? sort) => sort switch
    {
        null or "popular" => CommentSort.Popular,
        "date" => CommentSort.Date,
        _ => null,
    };

    private static CommentView[] Views(
        IReadOnlyList<ShownComment> shown,
        CommentLimits limits,
        IReadOnlySet<Guid> blocked,
        IReadOnlyDictionary<Guid, IReadOnlyList<CommentAttachmentView>> attachments,
        IReadOnlyDictionary<Guid, CommentMentionView> mentions) =>
        [
            .. shown.Select(s => View(
                s.Comment, s.Replies, limits, blocked, attachments.GetValueOrDefault(s.Comment.Id), mentions)),
        ];

    // The blogs the shown comments mention, read at once for the page (ADR-0165); a stub has no text.
    private static Task<IReadOnlyDictionary<Guid, CommentMentionView>> MentionsAsync(
        IBlogDirectory blogs, IReadOnlyList<ShownComment> shown, CancellationToken ct) =>
        CommentMentions.ViewsAsync(blogs, shown.Where(s => !s.Comment.IsDeleted).Select(s => s.Comment.Text), ct);

    // The authors of the shown comments, read at once (#367): a stub and a guest comment name no account.
    private static Task<IReadOnlyList<CommentAuthorView>> AuthorsAsync(
        IBlogDirectory blogs, IReadOnlyList<ShownComment> shown, CancellationToken ct) =>
        CommentAuthors.ViewsAsync(
            blogs, shown.Where(s => !s.Comment.IsDeleted).Select(s => s.Comment.AuthorAccountId), ct);

    // The attachments of the shown comments that are not deleted: a stub shows none (ADR-0139).
    private static Task<IReadOnlyDictionary<Guid, IReadOnlyList<CommentAttachmentView>>> AttachmentsAsync(
        CommentsDbContext db, IMediaLibrary media, IReadOnlyList<ShownComment> shown, CancellationToken ct) =>
        CommentAttachments.ViewsAsync(
            db, media, [.. shown.Where(s => !s.Comment.IsDeleted).Select(s => s.Comment.Id)], ct);

    // The accounts the signed-in reader blocked (ADR-0091); none for a guest.
    private static async Task<IReadOnlySet<Guid>> BlockedByReaderAsync(
        ClaimsPrincipal user, IBlockList blocks, CancellationToken ct) =>
        AccountOf(user) is { } reader ? await blocks.BlockedByAsync(reader, ct) : new HashSet<Guid>();

    // A stub names no author: the comment is gone, only the place of its replies stays (ADR-0059).
    internal static CommentView View(
        Comment comment,
        int replies,
        CommentLimits limits,
        IReadOnlySet<Guid>? blocked = null,
        IReadOnlyList<CommentAttachmentView>? attachments = null,
        IReadOnlyDictionary<Guid, CommentMentionView>? mentions = null) => new(
        comment.Id,
        comment.PostId,
        comment.ParentId,
        comment.Depth,
        comment.Kind == CommentKind.Guest ? "guest" : "native",
        comment.IsDeleted ? null : comment.AuthorAccountId,
        !comment.IsDeleted && comment.Guest is { } guest ? new GuestAuthorView(guest.Name, guest.Url?.AbsoluteUri) : null,
        comment.Text,
        comment.CreatedAt,
        comment.IsDeleted ? null : comment.EditedAt,
        CommentRules.EditableUntil(comment, limits.EditWindow),
        comment.IsDeleted,
        replies,
        !comment.IsDeleted && comment.AuthorAccountId is { } author && blocked?.Contains(author) == true,
        comment.IsDeleted ? [] : attachments ?? [],
        comment.IsDeleted || mentions is null
            ? new Dictionary<Guid, CommentMentionView>()
            : CommentMentions.Of(comment.Text, mentions),
        comment.PinnedAt is not null,
        !comment.IsDeleted && comment.HeldAt is not null);

    // The account of a signed-in request: the sub claim of the access token (FR-ID-2).
    internal static Guid? AccountOf(ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true
        && Guid.TryParse((user.FindFirst("sub") ?? user.FindFirst(ClaimTypes.NameIdentifier))?.Value, out var id)
            ? id
            : null;
}
