using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Platform.Http;
using Platform.Http.Problems;
using Platform.Messaging;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Editor.Contracts;
using Platform.Modules.Media.Contracts;
using Platform.Modules.Moderation.Contracts;
using Platform.Modules.Polls.Contracts;

namespace Platform.Modules.Posts;

/// <summary>A version in the history of a post (E07-09, ADR-0156).</summary>
/// <param name="Number">1 for the first version, one more for each next.</param>
/// <param name="Kind">
/// What made it: <c>published</c>, <c>edited</c>, <c>republished</c> (published again after being taken off) or
/// <c>restored</c> (an earlier version brought back).
/// </param>
/// <param name="RestoredFrom">For a <c>restored</c> version, the number of the version brought back.</param>
/// <param name="CreatedAt">When it was made.</param>
/// <param name="Title">The title then; <c>null</c> for a post without one.</param>
/// <param name="Words">How many words the text had.</param>
/// <param name="Current">Whether it is what the post holds now.</param>
/// <param name="ByCoAuthor">Whether the post's co-author made it (E07-13, ADR-0232), not the author.</param>
/// <param name="CoAuthor">
/// The personal blog of the co-author who made it; <c>null</c> for the author's version and when that blog is gone.
/// </param>
public sealed record PostVersionSummary(
    int Number,
    string Kind,
    int? RestoredFrom,
    DateTimeOffset CreatedAt,
    string? Title,
    int Words,
    bool Current,
    bool ByCoAuthor = false,
    FeedBlogView? CoAuthor = null);

/// <summary>The history of a post, the newest version first (E07-09, ADR-0156).</summary>
/// <param name="Items">The versions the post keeps.</param>
/// <param name="Cap">How many versions a post keeps: the oldest goes when one more is made.</param>
public sealed record PostVersionList(IReadOnlyList<PostVersionSummary> Items, int Cap);

/// <summary>One version of a post with its content (E07-09, ADR-0156).</summary>
/// <param name="Number">Its number.</param>
/// <param name="Kind"><c>published</c>, <c>edited</c>, <c>republished</c> or <c>restored</c>.</param>
/// <param name="RestoredFrom">For a <c>restored</c> version, the number of the version brought back.</param>
/// <param name="CreatedAt">When it was made.</param>
/// <param name="Title">The title then.</param>
/// <param name="Body">The cleaned block document then, as the post stored it.</param>
/// <param name="Cover">The cover then, the uploaded image; <c>null</c> without one.</param>
/// <param name="Comments">Who could comment: <c>everyone</c>, <c>subscribers</c> or <c>nobody</c>.</param>
/// <param name="Blocks">The plain text of each block, in order: what the history compares.</param>
/// <param name="Current">Whether it is what the post holds now.</param>
/// <param name="DropsPolls">
/// Whether bringing it back would remove a poll the post has now, its votes with it: the version has no such poll.
/// </param>
public sealed record PostVersionView(
    int Number,
    string Kind,
    int? RestoredFrom,
    DateTimeOffset CreatedAt,
    string? Title,
    JsonObject Body,
    Guid? Cover,
    string Comments,
    IReadOnlyList<BlockText> Blocks,
    bool Current,
    bool DropsPolls);

/// <summary>Bringing a version back.</summary>
/// <param name="ExpectedRevision">
/// The <see cref="PostView.Revision"/> the author saw (ADR-0131): when the post has moved on since, the rollback is
/// refused with 409. Missing brings the version back over whatever the post is now.
/// </param>
public sealed record RestoreVersionInput(int? ExpectedRevision = null);

/// <summary>
/// <c>/api/v1/posts/{id}/versions</c> (E07-09, FR-POST, ADR-0156): the author's history of the published content of
/// their post, one version with its text, and bringing an earlier version back as a new one. No one else sees it.
/// </summary>
public sealed class PostVersionEndpoints : IApiEndpoints
{
    public const string VersionNotFoundCode = "posts.version_not_found";

    public void MapV1(IEndpointRouteBuilder v1)
    {
        var versions = v1.MapGroup("/posts/{id:guid}/versions").WithTags("Posts").RequireAuthorization();
        versions.MapGet("/", ListAsync)
            .Produces<PostVersionList>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("ListPostVersions")
            .WithSummary("The versions of the author's post, the newest first");
        versions.MapGet("/{number:int}", GetAsync)
            .Produces<PostVersionView>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetPostVersion")
            .WithSummary("One version of the author's post with its content and the text of its blocks");
        versions.MapPost("/{number:int}/restore", RestoreAsync)
            .RequiresUnrestrictedAccount()
            .Produces<PostView>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("RestorePostVersion")
            .WithSummary("Brings a version of the author's published post back as a new version, with every check of an edit");
    }

    private static async Task<IResult> ListAsync(
        Guid id, ClaimsPrincipal user, PostsDbContext db, IBlogDirectory blogs, CancellationToken ct)
    {
        var (post, refused) = await AuthorsPostAsync(id, user, db, ct);
        if (refused is not null)
        {
            return refused;
        }

        var versions = await db.PostVersions.AsNoTracking()
            .Where(v => v.PostId == id)
            .OrderByDescending(v => v.Number)
            .Take(PostVersions.Cap)
            .ToListAsync(ct);
        var coAuthors = (await blogs.CardsAsync(
                [], [.. versions.Select(v => v.CoAuthorAccountId).OfType<Guid>().Distinct()], ct))
            .Where(c => c.Kind == BlogKind.Personal && c.OwnerAccountId is not null)
            .GroupBy(c => c.OwnerAccountId!.Value)
            .ToDictionary(g => g.Key, g => FeedPostViews.View(g.First()));
        return TypedResults.Ok(new PostVersionList(
            [
                .. versions.Select(v => new PostVersionSummary(
                    v.Number,
                    PostVersions.KindNames[v.Kind],
                    v.RestoredFrom,
                    v.CreatedAt,
                    v.Title,
                    PostText.Of(v.Body).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length,
                    v.Revision == post!.Revision,
                    v.CoAuthorAccountId is not null,
                    v.CoAuthorAccountId is { } coAuthor ? coAuthors.GetValueOrDefault(coAuthor) : null)),
            ],
            PostVersions.Cap));
    }

    private static async Task<IResult> GetAsync(
        Guid id, int number, ClaimsPrincipal user, PostsDbContext db, CancellationToken ct)
    {
        var (post, refused) = await AuthorsPostAsync(id, user, db, ct);
        if (refused is not null)
        {
            return refused;
        }

        if (await db.PostVersions.AsNoTracking().SingleOrDefaultAsync(v => v.PostId == id && v.Number == number, ct)
            is not { } version)
        {
            return ApiProblems.NotFound(VersionNotFoundCode);
        }

        var body = JsonNode.Parse(version.Body)!.AsObject();
        var dropsPolls = PostPollBlocks.PollIds(JsonNode.Parse(post!.Body)!.AsObject())
            .Except(PostPollBlocks.PollIds(body))
            .Any();
        return TypedResults.Ok(new PostVersionView(
            version.Number,
            PostVersions.KindNames[version.Kind],
            version.RestoredFrom,
            version.CreatedAt,
            version.Title,
            body,
            version.CoverMediaId,
            PostRules.CommentPolicyNames[version.CommentPolicy],
            PostText.Blocks(body),
            version.Revision == post.Revision,
            dropsPolls));
    }

    // A rollback is an edit (ADR-0156): the version's document goes through the same save as the author's edit — the
    // block schemas, link cards, pictures and cover still the author's, the checks of publishing, the polls — and
    // becomes a new version; nothing in the history is rewritten. The choice for search engines is not a part of a version:
    // an old text brought back does not open a closed page again (ADR-0228).
    private static async Task<IResult> RestoreAsync(
        Guid id,
        int number,
        RestoreVersionInput? input,
        ClaimsPrincipal user,
        PostsDbContext db,
        IModuleOutbox<PostsDbContext> outbox,
        IBlogDirectory blogs,
        IBlockDocumentValidator validator,
        ILinkCards cards,
        IPostPolls polls,
        IMediaLibrary media,
        FeedPageCache feed,
        ISpamCheck spam,
        IHeldContent held,
        ILegalBlocks legalBlocks,
        TimeProvider time,
        CancellationToken ct)
    {
        if (PostEndpoints.AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        var post = await db.Posts.SingleOrDefaultAsync(p => p.Id == id, ct);
        if (ChangeProblem(post, account) is { } refused)
        {
            return refused;
        }

        if (post!.Status != PostStatus.Published)
        {
            // Only what readers see is rolled back; a post taken off is edited in the editor (ADR-0155).
            return ApiProblems.Conflict(PostEndpoints.NotPublishedCode, "Only a published post brings a version back.");
        }

        if (await db.PostVersions.AsNoTracking().SingleOrDefaultAsync(v => v.PostId == id && v.Number == number, ct)
            is not { } version)
        {
            return ApiProblems.NotFound(VersionNotFoundCode);
        }

        var body = JsonNode.Parse(version.Body)!.AsObject();
        PostPollBlocks.KeepCurrent(body, JsonNode.Parse(post.Body)!.AsObject());
        var edit = new PostInput(
            JsonSerializer.SerializeToElement(body),
            BlogId: null,
            version.Title,
            input?.ExpectedRevision,
            version.CoverMediaId,
            PostRules.CommentPolicyNames[version.CommentPolicy]);
        return await PostEndpoints.SaveEditAsync(
            post,
            edit,
            account,
            new PostEndpoints.EditServices(db, outbox, blogs, validator, cards, polls, media, feed, spam, held, legalBlocks, time),
            version.Number,
            ct);
    }

    // The author's post, or the problem: not found for anyone who may not see it, refused for another reader.
    private static async Task<(Post? Post, IResult? Problem)> AuthorsPostAsync(
        Guid id, ClaimsPrincipal user, PostsDbContext db, CancellationToken ct)
    {
        if (PostEndpoints.AccountOf(user) is not { } account)
        {
            return (null, TypedResults.Unauthorized());
        }

        var post = await db.Posts.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, ct);
        return (post, ChangeProblem(post, account));
    }

    private static IResult? ChangeProblem(Post? post, Guid account) =>
        post is null || !PostRules.MaySee(post, account) ? ApiProblems.NotFound(PostEndpoints.PostNotFoundCode)
        : !PostRules.MayChange(post, account) ? ApiProblems.Forbidden(PostEndpoints.NotAuthorCode, "Only the author reads the history of a post.")
        : null;
}
