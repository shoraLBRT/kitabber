using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Platform.Http;
using Platform.Http.Problems;
using Platform.Http.RateLimiting;
using Platform.Messaging;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Media.Contracts;
using Platform.Modules.Moderation.Contracts;
using Platform.Modules.Posts.Contracts;
using Platform.Modules.Preferences.Contracts;

namespace Platform.Modules.Posts;

/// <summary>Whom to invite as the co-author of a post (E07-13, ADR-0232).</summary>
/// <param name="Nickname">The nickname of the person's blog, with or without <c>@</c>, any case.</param>
public sealed record CoAuthorInput(string? Nickname);

/// <summary>
/// <c>/api/v1/posts/{id}/co-author</c> (E07-13, FR-POST, ADR-0232): the author of a published post invites one person,
/// who becomes the co-author only by accepting. From then on the post shows the co-author, is in both blogs, and the
/// co-author edits its title and text. Until then no one but the two of them knows of the invitation
/// (<see cref="PostView.CoAuthorInvitation"/>).
/// </summary>
public sealed class CoAuthorEndpoints : IApiEndpoints
{
    /// <summary>The person cannot be invited now: one of the two blocked the other, or the person is banned.</summary>
    public const string UnavailableCode = "posts.co_author_unavailable";

    /// <summary>The post already has a co-author or an invitation of someone else that waits.</summary>
    public const string TakenCode = "posts.co_author_taken";

    /// <summary>There is no invitation of the signed-in person to answer, such as one the author withdrew.</summary>
    public const string InvitationNotFoundCode = "posts.co_author_invitation_not_found";

    /// <summary>The antispam holds the post for a moderator: no one is invited to it until it is approved.</summary>
    public const string UnderReviewCode = "posts.under_review";

    public const string UnknownPersonMessage = "Человека с таким адресом нет.";

    public const string SelfMessage = "Себя пригласить нельзя: вы уже автор.";

    /// <summary>The rate limit of invitations: each may notify a stranger.</summary>
    public const string Policy = "posts.co-author-invitations";

    /// <summary>Twenty invitations a day per account.</summary>
    public static RateLimitPolicy PolicyDefaults { get; } = new(20, TimeSpan.FromDays(1));

    public void MapV1(IEndpointRouteBuilder v1)
    {
        var coAuthor = v1.MapGroup("/posts/{id:guid}/co-author").WithTags("Posts");
        coAuthor.MapPut("/", InviteAsync)
            .RequiresUnrestrictedAccount()
            .RequireAuthorization(AccountPolicies.ConfirmedEmail)
            .WithRateLimit(Policy)
            .Produces<PostView>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status451UnavailableForLegalReasons)
            .WithName("InviteCoAuthor")
            .WithSummary("Invites a person to be the co-author of the author's published post; the same person again changes nothing");
        coAuthor.MapPost("/accept", AcceptAsync)
            .RequiresUnrestrictedAccount()
            .RequireAuthorization(AccountPolicies.ConfirmedEmail)
            .Produces<PostView>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status451UnavailableForLegalReasons)
            .WithName("AcceptCoAuthorInvitation")
            .WithSummary("Accepts the invitation: the signed-in person becomes the co-author of the post");
        coAuthor.MapDelete("/", RemoveAsync)
            .AllowedWhileRestricted("Declining an invitation and ending a co-authorship write nothing.")
            .RequireAuthorization()
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("RemoveCoAuthor")
            .WithSummary("The author withdraws the invitation or takes the co-author off; the invited person declines; the co-author leaves");
    }

    private static async Task<IResult> InviteAsync(
        Guid id,
        CoAuthorInput input,
        ClaimsPrincipal user,
        PostsDbContext db,
        IModuleOutbox<PostsDbContext> outbox,
        IBlogDirectory blogs,
        IMediaLibrary media,
        IBlockList blocks,
        IAccountRestrictions restrictions,
        IHeldContent held,
        ILegalBlocks legalBlocks,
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

        if (post!.IsRepost)
        {
            return ApiProblems.Conflict(PostEndpoints.RepostNotEditableCode, "A repost has no co-author.");
        }

        // A draft is its author's alone (ADR-0029): the invited person is shown only what every reader is.
        if (post.Status != PostStatus.Published)
        {
            return ApiProblems.Conflict(PostEndpoints.NotPublishedCode, "Only a published post gets a co-author.");
        }

        if (await LegallyBlocked.ProblemAsync(legalBlocks, post.Id, null, ct) is { } blocked)
        {
            return blocked;
        }

        if (await held.PostHoldAsync(post.Id, ct) != PostHold.None)
        {
            return ApiProblems.Conflict(UnderReviewCode, "The post waits for a moderator.");
        }

        if (await blogs.FindPersonByNicknameAsync(input.Nickname, ct) is not { } person)
        {
            return NicknameProblem(UnknownPersonMessage);
        }

        if (person == account)
        {
            return NicknameProblem(SelfMessage);
        }

        if (await IsUnavailableAsync(account, person, blocks, ct)
            || await restrictions.ContentBlockedAsync(person, ct) is not null)
        {
            return Unavailable();
        }

        var waiting = await db.CoAuthorInvitations.AsNoTracking().SingleOrDefaultAsync(i => i.PostId == id, ct);
        if (post.CoAuthorAccountId is not null || (waiting is not null && waiting.AccountId != person))
        {
            return Taken();
        }

        if (waiting is null)
        {
            var now = time.GetUtcNow();
            db.CoAuthorInvitations.Add(new CoAuthorInvitation { PostId = id, AccountId = person, InvitedAt = now });
            await outbox.Publish(new CoAuthorInvited(id, account, person, now), ct);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException e) when (e.InnerException is PostgresException
            {
                SqlState: PostgresErrorCodes.UniqueViolation,
            })
            {
                // Two invitations at once: the other one won.
                return Taken();
            }
        }

        return TypedResults.Ok(await ViewAsync(post, account, db, media, blogs, legalBlocks, ct));
    }

    private static async Task<IResult> AcceptAsync(
        Guid id,
        ClaimsPrincipal user,
        PostsDbContext db,
        IBlogDirectory blogs,
        IMediaLibrary media,
        IBlockList blocks,
        IHeldContent held,
        ILegalBlocks legalBlocks,
        FeedPageCache feed,
        CancellationToken ct)
    {
        if (PostEndpoints.AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        var post = await db.Posts.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, ct);
        if (await PostEndpoints.HiddenProblemAsync(post, account, held, legalBlocks, ct) is { } hidden)
        {
            return hidden;
        }

        if (!await db.CoAuthorInvitations.AnyAsync(i => i.PostId == id && i.AccountId == account, ct))
        {
            return ApiProblems.NotFound(InvitationNotFoundCode);
        }

        // One of the two may have blocked the other since the invitation was made.
        if (await IsUnavailableAsync(post!.AuthorAccountId, account, blocks, ct))
        {
            return Unavailable();
        }

        // The person's blog shows the post from now on, so there is one.
        await blogs.EnsurePersonalBlogAsync(account, ct);

        // Straight in the database: an edit saved at the same moment neither fails nor undoes it, and an invitation the
        // author has just withdrawn is not accepted.
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            if (await db.CoAuthorInvitations.Where(i => i.PostId == id && i.AccountId == account).ExecuteDeleteAsync(ct) == 0
                || await db.Posts
                    .Where(p => p.Id == id && p.Status == PostStatus.Published && p.CoAuthorAccountId == null)
                    .ExecuteUpdateAsync(set => set.SetProperty(p => p.CoAuthorAccountId, account), ct) == 0)
            {
                return ApiProblems.NotFound(InvitationNotFoundCode);
            }

            await transaction.CommitAsync(ct);
        }

        await feed.InvalidateAsync(ct);
        post = await db.Posts.AsNoTracking().SingleAsync(p => p.Id == id, ct);
        return TypedResults.Ok(await ViewAsync(post, account, db, media, blogs, legalBlocks, ct));
    }

    // One address ends it for each of the three, also while the post is taken off or blocked: no one is kept in it.
    private static async Task<IResult> RemoveAsync(
        Guid id, ClaimsPrincipal user, PostsDbContext db, FeedPageCache feed, CancellationToken ct)
    {
        if (PostEndpoints.AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        var isAuthor = await db.Posts.AnyAsync(p => p.Id == id && p.AuthorAccountId == account, ct);
        var withdrawn = await db.CoAuthorInvitations
            .Where(i => i.PostId == id && (isAuthor || i.AccountId == account))
            .ExecuteDeleteAsync(ct);
        var removed = await db.Posts
            .Where(p => p.Id == id && p.CoAuthorAccountId != null && (isAuthor || p.CoAuthorAccountId == account))
            .ExecuteUpdateAsync(set => set.SetProperty(p => p.CoAuthorAccountId, (Guid?)null), ct);
        if (removed > 0)
        {
            await feed.InvalidateAsync(ct);
        }

        return isAuthor || withdrawn + removed > 0
            ? TypedResults.NoContent()
            : ApiProblems.NotFound(InvitationNotFoundCode);
    }

    private static async Task<PostView> ViewAsync(
        Post post,
        Guid reader,
        PostsDbContext db,
        IMediaLibrary media,
        IBlogDirectory blogs,
        ILegalBlocks legalBlocks,
        CancellationToken ct) =>
        await WithInvitationAsync(
            await PostEndpoints.ViewAsync(post, db, media, blogs, legalBlocks, ct), reader, db, blogs, ct);

    /// <summary>
    /// <paramref name="view"/> with the invitation that waits, when <paramref name="reader"/> is the author of the post or
    /// the invited person; no one else is told of it.
    /// </summary>
    internal static async Task<PostView> WithInvitationAsync(
        PostView view, Guid? reader, PostsDbContext db, IBlogDirectory blogs, CancellationToken ct)
    {
        if (reader is not { } account || view.Status != "published" || view.CoAuthorAccountId is not null
            || await db.CoAuthorInvitations.AsNoTracking().SingleOrDefaultAsync(i => i.PostId == view.Id, ct)
                is not { } invitation
            || (account != view.AuthorAccountId && account != invitation.AccountId))
        {
            return view;
        }

        var card = (await blogs.CardsAsync([], [invitation.AccountId], ct)).FirstOrDefault(c => c.Kind == BlogKind.Personal);
        return view with
        {
            CoAuthorInvitation = new CoAuthorInvitationView(
                invitation.AccountId == account, card is null ? null : FeedPostViews.View(card)),
        };
    }

    private static async Task<bool> IsUnavailableAsync(Guid author, Guid person, IBlockList blocks, CancellationToken ct) =>
        await blocks.IsBlockedAsync(person, author, ct) || await blocks.IsBlockedAsync(author, person, ct);

    // Which of the reasons it is is not said: a black list is no one else's business.
    private static IResult Unavailable() =>
        ApiProblems.Forbidden(UnavailableCode, "This person cannot be the co-author now.");

    private static IResult Taken() =>
        ApiProblems.Conflict(TakenCode, "The post has a co-author or an invitation that waits.");

    private static IResult NicknameProblem(string message) =>
        ApiProblems.Validation(new Dictionary<string, string[]> { ["nickname"] = [message] });
}
