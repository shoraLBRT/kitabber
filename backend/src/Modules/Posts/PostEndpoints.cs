using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Platform.Http;
using Platform.Http.Problems;
using Platform.Messaging;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Editor.Contracts;
using Platform.Modules.Media.Contracts;
using Platform.Modules.Moderation.Contracts;
using Platform.Modules.Polls.Contracts;
using Platform.Modules.Posts.Contracts;

namespace Platform.Modules.Posts;

/// <summary>What a post is made of, when it is created or edited.</summary>
/// <param name="BlogId">
/// The blog: the author's personal blog or a topic. On creation, missing means the author's personal blog; on editing,
/// missing keeps the post where it is.
/// </param>
/// <param name="Title">The title; empty or missing for a short post without one.</param>
/// <param name="Body">The block document <c>{"version", "blocks": [{"id", "type", "data"}]}</c> (ADR-0023).</param>
/// <param name="ExpectedRevision">
/// On editing, the <see cref="PostView.Revision"/> the change was made from (ADR-0131): when the post has moved on since,
/// the edit is refused with 409 and nothing is overwritten. Missing edits whatever the post is now.
/// </param>
/// <param name="Cover">
/// The cover of the post's card and of its link preview (E05-24, ADR-0150): an image the author uploaded. Like the
/// title, missing means none, also on editing.
/// </param>
/// <param name="Comments">
/// Who may comment (E05-24, ADR-0150): <c>everyone</c>, <c>subscribers</c> (of the author's blog) or <c>nobody</c>.
/// Like the blog, missing means <c>everyone</c> on creation and keeps the choice on editing.
/// </param>
/// <param name="ReplyToPostId">
/// On creation only, the published post the new one replies to (E07-10, ADR-0163); a repost names its original. It is
/// set once: editing ignores it and keeps the target.
/// </param>
/// <param name="NoIndex">
/// Whether search engines are asked not to index the post (ADR-0228). Like <paramref name="Comments"/>, missing means
/// <c>false</c> on creation and keeps the choice on editing.
/// </param>
public sealed record PostInput(
    JsonElement Body,
    Guid? BlogId = null,
    string? Title = null,
    int? ExpectedRevision = null,
    Guid? Cover = null,
    string? Comments = null,
    Guid? ReplyToPostId = null,
    bool? NoIndex = null);

/// <summary>The cover of a post (E05-24, ADR-0150), cut to the proportions of a link preview.</summary>
/// <param name="Media">The uploaded image it is.</param>
/// <param name="Sources">The signed sources of the card's picture, 1.91 : 1, narrowest first (ADR-0040).</param>
/// <param name="Preview">What the card shows until it loads (ADR-0067); <c>null</c> without a preview.</param>
/// <param name="OpenGraphImage">The absolute link of the 1200 by 630 JPEG that <c>og:image</c> names.</param>
public sealed record PostCoverView(
    Guid Media, IReadOnlyList<ImageSource> Sources, ImagePreview? Preview, Uri OpenGraphImage);

/// <summary>The external source of a post carried over from Telegram (ADR-0003).</summary>
/// <param name="Channel">The channel in the external service.</param>
/// <param name="Message">The message in that channel.</param>
/// <param name="Url">The link to the original, when there is one.</param>
public sealed record PostSourceView(string Channel, string Message, string? Url);

/// <summary>A blog a post mentions, as it is now (E05-21, ADR-0148): the reader's page draws the mention from it.</summary>
/// <param name="Id">The blog.</param>
/// <param name="Name">Its name now; <c>null</c> until the owner sets it.</param>
/// <param name="Nickname">Its short address now, without <c>@</c>; <c>null</c> until the owner sets it.</param>
public sealed record PostMentionView(Guid Id, string? Name, string? Nickname);

/// <summary>An invitation to be the co-author of a post that waits for an answer (E07-13, ADR-0232).</summary>
/// <param name="ForReader">Whether the reader is the invited person, who accepts or declines; otherwise the author.</param>
/// <param name="Person">The personal blog of the invited person; <c>null</c> when it is gone.</param>
public sealed record CoAuthorInvitationView(bool ForReader, FeedBlogView? Person);

/// <summary>A post (FR-POST).</summary>
/// <param name="Id">The post's identifier.</param>
/// <param name="BlogId">The blog it is in.</param>
/// <param name="AuthorAccountId">Its author.</param>
/// <param name="Title"><c>null</c> for a short post.</param>
/// <param name="Slug">
/// The slug of the post's address <c>&lt;blog address&gt;/&lt;id&gt;-&lt;slug&gt;</c>, transliterated from the title
/// (ADR-0041); <c>null</c> for a post without a title, whose address ends with the id alone.
/// </param>
/// <param name="Body">The cleaned block document.</param>
/// <param name="Status"><c>draft</c> (only the author sees it) or <c>published</c>.</param>
/// <param name="Origin"><c>native</c> or <c>telegram</c>.</param>
/// <param name="Source">Where a carried-over post came from; <c>null</c> for a native post.</param>
/// <param name="CreatedAt">When it was created.</param>
/// <param name="UpdatedAt">When it last changed.</param>
/// <param name="PublishedAt">
/// When it was first published; <c>null</c> for a post never published. A <c>draft</c> with a date is a post its author
/// took off (E07-08, ADR-0155).
/// </param>
/// <param name="Images">
/// The pictures of the image blocks (ADR-0049), keyed by the file id the block names: signed sources of a responsive
/// picture (ADR-0040), widest last. A file that is no longer an uploaded image has no entry.
/// </param>
/// <param name="ImagePreviews">
/// What each picture of <paramref name="Images"/> is shown as until it loads (ADR-0067): the dominant colour and a
/// tiny blurred stand-in, by the same key. A picture without a preview has no entry.
/// </param>
/// <param name="Mentions">
/// The blogs the text mentions (E05-21, ADR-0148), keyed by the id a mention holds, with their names as they are now; a
/// blog that is gone has no entry and its mention is drawn as «удалённый аккаунт».
/// </param>
/// <param name="ViewCount">
/// How many people opened the post, each counted once a day; bots and the author are not counted (E07-06, ADR-0071).
/// </param>
/// <param name="RepostOfPostId">
/// For a repost, the post it reposts (E10-08, ADR-0117): a repost has no title and no blocks, only
/// <paramref name="RepostText"/>; <c>null</c> for an ordinary post.
/// </param>
/// <param name="RepostText">What the reposter wrote over the repost; <c>null</c> without a text.</param>
/// <param name="PinnedAt">
/// When the author pinned the post at the top of their blog (E04-07, ADR-0126); <c>null</c> when it is not pinned.
/// </param>
/// <param name="Revision">
/// The version of the text (E05-22, ADR-0131): 1 for a new post, one more with every edit; an edit names it in
/// <see cref="PostInput.ExpectedRevision"/>.
/// </param>
/// <param name="Cover">
/// The cover the author chose (E05-24, ADR-0150); <c>null</c> without one, or when the file is no longer an image.
/// </param>
/// <param name="Comments">Who may comment (E05-24, ADR-0150): <c>everyone</c>, <c>subscribers</c> or <c>nobody</c>.</param>
/// <param name="ReadingMinutes">
/// How many minutes the post takes to read (E07-15, ADR-0154), rounded; 0 for a post under half a minute and for a
/// repost, which show no time.
/// </param>
/// <param name="EditedAt">
/// When the author last changed the text after the post was first published (E07-09, ADR-0156); <c>null</c> while it is
/// as published. Readers see «изменено» by the date.
/// </param>
/// <param name="EmbeddedPosts">
/// The cards of the posts the body embeds (E05-20, ADR-0160), keyed by the id an <c>embeddedPost</c> block holds, as
/// they are now for the reader; a deleted post has no entry and is drawn as «Пост удалён». The card of the post this
/// one replies to (<paramref name="ReplyToPostId"/>) is here too, by the same rules.
/// </param>
/// <param name="ReplyToPostId">
/// The post this one replies to (E07-10, ADR-0163); <c>null</c> for a post that replies to nothing. Its card is in
/// <paramref name="EmbeddedPosts"/> under this id, or missing when the original is deleted.
/// </param>
/// <param name="ImageLoops">
/// The looping videos of the animated GIFs among <paramref name="Images"/> (E06-08, ADR-0164), by the same key: the page
/// plays one muted in a loop over the picture, which stays the fallback. A picture without a ready video has no entry.
/// </param>
/// <param name="UnderReview">
/// The antispam holds the published post for a moderator (E15-23a, ADR-0183): it is out of the feeds and the search
/// until approved, and its author sees «На проверке». Always <c>false</c> for everyone else, and for a post only flagged
/// (ADR-0181).
/// </param>
/// <param name="Premoderated">
/// The post is one of the first posts of a new account and waits for a moderator (E15-09, ADR-0188): no one but its
/// author sees it until approved, and then it is published with its first date. Set, with
/// <paramref name="UnderReview"/>, for its author alone.
/// </param>
/// <param name="Editorial">
/// The post is a material of the platform, «материал редакции» (E07-14, ADR-0194): its card and page say so.
/// </param>
/// <param name="HomePinned">
/// The editorial staff pinned the post at the top of the main feeds (E07-14, ADR-0194); those feeds show it first.
/// </param>
/// <param name="ModerationWarning">
/// The warning a moderator put over the post, «предупреждение от модерации» (E15-06, ADR-0198): the card and the page
/// show its explanation above the post; <c>null</c> when there is none.
/// </param>
/// <param name="OpenGraphImage">
/// The picture of a link to the post (E17-01, ADR-0207), what <c>og:image</c> names: the absolute link of a 1200 by 630
/// JPEG of the cover, or else of the first picture of the body; <c>null</c> for a post without pictures.
/// </param>
/// <param name="NoIndex">
/// The author asks search engines not to index the post (ADR-0228). This is the post's own choice: the page is closed
/// also when its blog is.
/// </param>
/// <param name="CoAuthorAccountId">
/// The co-author, who accepted the author's invitation (E07-13, ADR-0232); <c>null</c> without one.
/// </param>
/// <param name="CoAuthor">The personal blog of the co-author; <c>null</c> without a co-author and when the blog is gone.</param>
/// <param name="CoAuthorInvitation">
/// The invitation that waits for an answer: only <c>GET /posts/{id}</c> and the co-author's own addresses give it, only to
/// the author and the invited person; <c>null</c> for everyone else.
/// </param>
public sealed record PostView(
    Guid Id,
    Guid BlogId,
    Guid AuthorAccountId,
    string? Title,
    string? Slug,
    JsonObject Body,
    string Status,
    string Origin,
    PostSourceView? Source,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? PublishedAt,
    IReadOnlyDictionary<Guid, IReadOnlyList<ImageSource>> Images,
    IReadOnlyDictionary<Guid, ImagePreview> ImagePreviews,
    IReadOnlyDictionary<Guid, PostMentionView> Mentions,
    int ViewCount,
    Guid? RepostOfPostId = null,
    string? RepostText = null,
    DateTimeOffset? PinnedAt = null,
    int Revision = 1,
    PostCoverView? Cover = null,
    string Comments = "everyone",
    int ReadingMinutes = 0,
    DateTimeOffset? EditedAt = null,
    IReadOnlyDictionary<Guid, EmbeddedPostView>? EmbeddedPosts = null,
    Guid? ReplyToPostId = null,
    IReadOnlyDictionary<Guid, ImageLoop>? ImageLoops = null,
    bool UnderReview = false,
    bool Premoderated = false,
    bool Editorial = false,
    bool HomePinned = false,
    string? ModerationWarning = null,
    Uri? OpenGraphImage = null,
    bool NoIndex = false,
    Guid? CoAuthorAccountId = null,
    FeedBlogView? CoAuthor = null,
    CoAuthorInvitationView? CoAuthorInvitation = null);

/// <summary>
/// <c>/api/v1/posts</c> (FR-POST, ADR-0029): create a draft, read, edit and softly delete a post. A draft is seen only
/// by its author; only the author publishes and deletes, and a co-author edits the title and the text of a published post
/// beside the author (E07-13, ADR-0232). Publishing needs a confirmed email and passes the
/// checks of <see cref="PostChecks"/> (E05-09, ADR-0046).
/// </summary>
public sealed class PostEndpoints : IApiEndpoints
{
    /// <summary>A guest asked for a post its author keeps from guests (E04-10, ADR-0128).</summary>
    public const string SignInRequiredCode = "posts.sign_in_required";

    public const string PostNotFoundCode = "posts.post_not_found";
    public const string NotAuthorCode = "posts.not_author";
    public const string BlogForbiddenCode = "posts.blog_forbidden";

    /// <summary>The problem code of a post put in a topic the administration hid or merged (E15-12, ADR-0176).</summary>
    public const string TopicHiddenCode = "posts.topic_hidden";
    public const string RepostNotEditableCode = "posts.repost_not_editable";
    public const string RevisionConflictCode = "posts.revision_conflict";

    /// <summary>The author took the post off (E07-08, ADR-0155): its address answers 410 to everyone else.</summary>
    public const string PostUnpublishedCode = "posts.post_unpublished";

    /// <summary>The post is blocked on a request of an authority (E15-07, ADR-0191): 451 with who asked.</summary>
    public const string LegalBlockCode = PostLegalBlock.Code;

    /// <summary>Only a published post is taken off (E07-08, ADR-0155).</summary>
    public const string NotPublishedCode = "posts.not_published";

    /// <summary>A moderator took the post off (E15-04, ADR-0169): the author publishes it only once that is lifted.</summary>
    public const string HeldByModerationCode = "posts.held_by_moderation";

    /// <summary>A moderator removed the post from this topic (E15-04, ADR-0169): the author does not move it back.</summary>
    public const string BlogBarredCode = "posts.blog_barred";

    public void MapV1(IEndpointRouteBuilder v1)
    {
        var posts = v1.MapGroup("/posts").WithTags("Posts");
        posts.MapPost("/", CreateAsync)
            .RequiresUnrestrictedAccount()
            .RequireAuthorization()
            .Produces<PostView>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithName("CreatePost")
            .WithSummary("Creates a draft in the author's personal blog or in a topic");
        posts.MapGet("/{id:guid}", GetAsync)
            .Produces<PostView>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status410Gone)
            .ProducesProblem(StatusCodes.Status451UnavailableForLegalReasons)
            .WithName("GetPost")
            .WithSummary("A published post, or the signed-in author's own draft");
        posts.MapPut("/{id:guid}", UpdateAsync)
            .RequiresUnrestrictedAccount()
            .RequireAuthorization()
            .Produces<PostView>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status451UnavailableForLegalReasons)
            .WithName("UpdatePost")
            .WithSummary("Replaces the blog, the title and the body of the author's post; a co-author replaces the title and the body");
        posts.MapDelete("/{id:guid}", DeleteAsync)
            .AllowedWhileRestricted("Deleting one's own post cleans up.")
            .RequireAuthorization()
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("DeletePost")
            .WithSummary("Deletes the author's post softly");
        posts.MapPost("/{id:guid}/publish", PublishAsync)
            .RequiresUnrestrictedAccount()
            .RequireAuthorization(AccountPolicies.ConfirmedEmail)
            .Produces<PostView>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("PublishPost")
            .WithSummary("Publishes the author's draft once it passes the checks; a published post stays as it is");
        posts.MapPost("/{id:guid}/unpublish", UnpublishAsync)
            .AllowedWhileRestricted("Unpublishing one's own post cleans up.")
            .RequireAuthorization()
            .Produces<PostView>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("UnpublishPost")
            .WithSummary("Takes the author's published post off: a draft again, its address kept; taking it off again changes nothing");
    }

    private static async Task<IResult> CreateAsync(
        PostInput input,
        ClaimsPrincipal user,
        PostsDbContext db,
        IBlogDirectory blogs,
        IBlockDocumentValidator validator,
        ILinkCards cards,
        IPostPolls polls,
        IMediaLibrary media,
        ILegalBlocks legalBlocks,
        TimeProvider time,
        CancellationToken ct)
    {
        if (AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        var (body, invalid) = await SavedBodyAsync(input.Body, account, account, validator, cards, media, null, ct);
        if (invalid is not null)
        {
            return invalid;
        }

        // A new post without its own choice takes the default of the author's personal blog, also in a topic: the
        // choice is the author's (ADR-0150, ADR-0166).
        var initial = input.Comments is null
            ? PostRules.CommentPolicyOf((await blogs.EnsurePersonalBlogAsync(account, ct)).CommentDefault)
            : PostCommentPolicy.Everyone;
        var (commentPolicy, unset) = await SettingsAsync(input, initial, account, media, ct);
        if (unset is not null)
        {
            return unset;
        }

        // A reply names a published post; a repost stands for its original (ADR-0163).
        var original = input.ReplyToPostId is { } replyTo ? await PostReplies.TargetAsync(replyTo, db, legalBlocks, ct) : null;
        if (input.ReplyToPostId is not null && original is null)
        {
            return ApiProblems.Validation(
                new Dictionary<string, string[]> { ["replyToPostId"] = [PostReplies.NoTargetMessage] },
                "The post replied to is not a published post.");
        }

        var blog = input.BlogId is { } blogId
            ? await blogs.FindAsync(blogId, ct)
            : await blogs.EnsurePersonalBlogAsync(account, ct);
        if (BlogProblem(blog, account) is { } problem)
        {
            return problem;
        }

        // The post's id comes first: its polls are saved under it before the post itself (ADR-0146).
        var now = time.GetUtcNow();
        var postId = Guid.CreateVersion7(now);
        (body, invalid) = await WithPollsAsync(body, postId, account, polls, ct);
        if (invalid is not null)
        {
            return invalid;
        }

        var post = Post.CreateDraft(postId, account, blog!.Id, input.Title, body, now);
        post.Configure(input.Cover, commentPolicy, input.NoIndex ?? false);
        if (original is not null)
        {
            post.ReplyTo(original.Id);
        }

        db.Posts.Add(post);
        await db.SaveChangesAsync(ct);
        return TypedResults.Created($"/api/v1/posts/{post.Id}", await ViewAsync(post, db, media, blogs, legalBlocks, ct));
    }

    private static async Task<IResult> GetAsync(
        Guid id,
        ClaimsPrincipal user,
        PostsDbContext db,
        IMediaLibrary media,
        IBlogDirectory blogs,
        IEnumerable<IFeedExclusionSource> exclusionSources,
        IHeldContent held,
        ILegalBlocks legalBlocks,
        CancellationToken ct)
    {
        var post = await db.Posts.AsNoTracking().Where(p => p.Id == id).WithShownOriginals(db).SingleOrDefaultAsync(ct);
        if (post is not null && PostRules.IsGoneFor(post, AccountOf(user)))
        {
            // The author took the post off (ADR-0155): gone, not missing, so search engines drop the address.
            return ApiProblems.Problem(
                StatusCodes.Status410Gone, PostUnpublishedCode, "Gone", "Автор снял пост с публикации.");
        }

        if (post is null || !PostRules.MaySee(post, AccountOf(user)))
        {
            return ApiProblems.NotFound(PostNotFoundCode);
        }

        // Blocked on a request of an authority (ADR-0191): unavailable to everyone, the author too, with who asked.
        // So is a repost of it: it carries the original.
        if (await LegallyBlocked.ProblemAsync(legalBlocks, post.Id, post.RepostOfPostId, ct) is { } blocked)
        {
            return blocked;
        }

        // The first posts of a new account wait for a moderator seen by their author alone (ADR-0188).
        if (post.Status == PostStatus.Published && post.AuthorAccountId != AccountOf(user)
            && await held.PostHoldAsync(post.Id, ct) == PostHold.Premoderated)
        {
            return ApiProblems.NotFound(PostNotFoundCode);
        }

        // The author hid the profile and keeps the posts from guests (ADR-0128): the post is for signed-in readers.
        if (AccountOf(user) is null && (await blogs.GuestPrivacyAsync(ct)).AuthorsHiddenFromGuests.Contains(post.AuthorAccountId))
        {
            return ApiProblems.Forbidden(SignInRequiredCode, "Автор показывает посты только вошедшим.");
        }

        var view = await ForAuthorAsync(await ViewAsync(post, db, media, blogs, legalBlocks, ct), AccountOf(user), held, ct);
        view = await CoAuthorEndpoints.WithInvitationAsync(view, AccountOf(user), db, blogs, ct);
        if (view.EmbeddedPosts is { Count: > 0 })
        {
            // The cards of the embedded posts follow the reader's rules, as the feeds do (ADR-0160).
            var excluded = await ReaderExclusions.ForAsync(user, exclusionSources, ct);
            view = PostEmbeds.ForReader(view, excluded.Authors.ToHashSet());
        }

        return TypedResults.Ok(view);
    }

    private static async Task<IResult> UpdateAsync(
        Guid id,
        PostInput input,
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
        if (AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        var post = await db.Posts.SingleOrDefaultAsync(p => p.Id == id, ct);
        if (post is not null && post.AuthorAccountId != account && PostRules.MayEdit(post, account))
        {
            // A co-author edits only what they may read as any reader (ADR-0232).
            if (await HiddenProblemAsync(post, account, held, legalBlocks, ct) is { } hidden)
            {
                return hidden;
            }
        }
        else if (ChangeProblem(post, account) is { } refused)
        {
            return refused;
        }

        if (post!.IsRepost)
        {
            // A repost is only deleted, and reposted again if need be (ADR-0117).
            return ApiProblems.Conflict(RepostNotEditableCode, "A repost is not edited.");
        }

        return await SaveEditAsync(
            post, input, account, new EditServices(db, outbox, blogs, validator, cards, polls, media, feed, spam, held, legalBlocks, time), null, ct);
    }

    /// <summary>What saving an edit of a post needs (ADR-0029, ADR-0156).</summary>
    internal sealed record EditServices(
        PostsDbContext Db,
        IModuleOutbox<PostsDbContext> Outbox,
        IBlogDirectory Blogs,
        IBlockDocumentValidator Validator,
        ILinkCards Cards,
        IPostPolls Polls,
        IMediaLibrary Media,
        FeedPageCache Feed,
        ISpamCheck Spam,
        IHeldContent Held,
        ILegalBlocks LegalBlocks,
        TimeProvider Time);

    /// <summary>
    /// Saves <paramref name="input"/> as the new content of the author's <paramref name="post"/> with every check of an
    /// edit; an edit of a published post is a new version (E07-09, ADR-0156), <paramref name="restoredFrom"/> naming the
    /// version a rollback brings back. An edit by the co-author (E07-13, ADR-0232) changes the title and the body: the blog,
    /// the cover, who may comment and the choice for search engines stay as the author set them, whatever the input says.
    /// </summary>
    internal static async Task<IResult> SaveEditAsync(
        Post post, PostInput input, Guid account, EditServices services, int? restoredFrom, CancellationToken ct)
    {
        var (db, outbox, blogs, validator, cards, polls, media, feed, spam, held, legalBlocks, time) = services;

        var byCoAuthor = account != post.AuthorAccountId;
        if (byCoAuthor)
        {
            input = input with { BlogId = null, Cover = post.CoverMediaId, Comments = null, NoIndex = null };
        }

        // Two people edit a post with a co-author: an edit must say what it was made from (ADR-0232).
        if (post.CoAuthorAccountId is not null && input.ExpectedRevision is null)
        {
            return ApiProblems.Validation(new Dictionary<string, string[]>
            {
                ["expectedRevision"] = ["У поста есть соавтор: укажите версию, с которой сделана правка."],
            });
        }

        // The post changed since the editor read it, e.g. in another tab (ADR-0131): nothing is overwritten.
        if (input.ExpectedRevision is { } expected && expected != post.Revision)
        {
            return RevisionConflict();
        }

        var (body, invalid) = await SavedBodyAsync(
            input.Body, account, post.AuthorAccountId, validator, cards, media, token => FilesOfAsync(db, post, token), ct);
        if (invalid is not null)
        {
            return invalid;
        }

        var (commentPolicy, unset) = byCoAuthor
            ? (post.CommentPolicy, null)
            : await SettingsAsync(input, post.CommentPolicy, account, media, ct);
        if (unset is not null)
        {
            return unset;
        }

        if (input.BlogId is { } barred && barred != post!.BlogId && barred == post.BarredBlogId)
        {
            return ApiProblems.Conflict(BlogBarredCode, "A moderator removed the post from this topic.");
        }

        if (input.BlogId is { } blogId && blogId != post!.BlogId
            && BlogProblem(await blogs.FindAsync(blogId, ct), account) is { } problem)
        {
            return problem;
        }

        // A published post stays publishable: an edit is held to the same checks as publishing.
        if (post!.Status == PostStatus.Published
            && PostChecks.Problems(PostRules.CleanTitle(input.Title), body, validator) is { Count: > 0 } unpublishable)
        {
            return ApiProblems.Validation(unpublishable, "The post does not pass the checks of publishing.");
        }

        (body, var pollsInvalid) = await WithPollsAsync(body, post.Id, post.AuthorAccountId, polls, ct);
        if (pollsInvalid is not null)
        {
            return pollsInvalid;
        }

        var mentionedBefore = post.Status == PostStatus.Published ? PostMentions.Notified(post.Body) : [];
        // A post published before versions were kept gets its first version, as it was published, before the edit.
        var baseline = await PostVersions.BaselineAsync(db, post, ct);
        post.Configure(input.Cover, commentPolicy, input.NoIndex ?? post.NoIndex);
        post.Edit(input.BlogId ?? post.BlogId, input.Title, body, time.GetUtcNow());
        // An edit of a published post (a rollback too) passes the antispam (ADR-0172); a draft does when published.
        var verdict = post.Status == PostStatus.Published
            ? await spam.CheckAsync(PostSpam.Request(post), ct)
            : SpamVerdict.Clean;
        if (verdict.IsRejected)
        {
            return PostSpam.Refusal(verdict);
        }

        if (post.Status == PostStatus.Published)
        {
            // A saved edit of the published post is a version; a draft's autosaves are not (ADR-0156).
            await PostVersions.RecordAsync(
                db,
                post,
                restoredFrom is null ? PostVersionKind.Edited : PostVersionKind.Restored,
                post.UpdatedAt,
                baseline,
                restoredFrom,
                byCoAuthor ? account : null,
                ct);

            // What readers find the post by changed (ADR-0094); a draft is not in search.
            await outbox.Publish(new PostChanged(post.Id, post.UpdatedAt), ct);

            // Only the blogs the edit mentions anew are told (ADR-0148); a draft tells no one until it is published, nor
            // an edit that waits for a moderator (ADR-0172).
            if (!verdict.IsHeld && PostMentions.Notified(post.Body).Except(mentionedBefore).ToList() is { Count: > 0 } added)
            {
                // From whoever wrote the mention, so a black list with the co-author in it holds (ADR-0232).
                await outbox.Publish(new PostMentioned(post.Id, account, added, post.UpdatedAt), ct);
            }
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Another edit of the same revision was saved first.
            return RevisionConflict();
        }
        catch (DbUpdateException e) when (IsVersionTaken(e))
        {
            // Another edit took the number of this version first (ADR-0156).
            return RevisionConflict();
        }

        if (post.Status == PostStatus.Published)
        {
            await feed.InvalidateAsync(ct);
        }

        return TypedResults.Ok(await ForAuthorAsync(await ViewAsync(post, db, media, blogs, legalBlocks, ct), account, held, ct));
    }

    private static async Task<IResult> PublishAsync(
        Guid id,
        ClaimsPrincipal user,
        PostsDbContext db,
        IModuleOutbox<PostsDbContext> outbox,
        IBlockDocumentValidator validator,
        IMediaLibrary media,
        IBlogDirectory blogs,
        FeedPageCache feed,
        ISpamCheck spam,
        IHeldContent held,
        ILegalBlocks legalBlocks,
        TimeProvider time,
        CancellationToken ct)
    {
        if (AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        var post = await db.Posts.SingleOrDefaultAsync(p => p.Id == id, ct);
        if (ChangeProblem(post, account) is { } refused)
        {
            return refused;
        }

        if (post!.Status == PostStatus.Published)
        {
            return TypedResults.Ok(await ForAuthorAsync(await ViewAsync(post, db, media, blogs, legalBlocks, ct), account, held, ct));
        }

        if (post.IsHeldByModeration)
        {
            return ApiProblems.Conflict(
                HeldByModerationCode, "A moderator took the post off; it is published again only when that is lifted.");
        }

        if (PostChecks.Problems(post.Title, post.Body, validator) is { Count: > 0 } problems)
        {
            return ApiProblems.Validation(problems, "The post does not pass the checks of publishing.");
        }

        // The antispam goes last (ADR-0172): a rejected draft stays a draft; one held for a moderator is published, out
        // of the feeds until approved, and its first publication tells no one. The first publication of a post of a new
        // account is premoderated (ADR-0188): the antispam counts the author's posts.
        var request = PostSpam.Request(post);
        if (post.PublishedAt is null)
        {
            request = request with
            {
                AuthorPostsBefore = await db.Posts.CountAsync(
                    p => p.AuthorAccountId == post.AuthorAccountId && p.Id != post.Id
                        && p.Status == PostStatus.Published && p.RepostOfPostId == null,
                    ct),
            };
        }

        var verdict = await spam.CheckAsync(request, ct);
        if (verdict.IsRejected)
        {
            return PostSpam.Refusal(verdict);
        }

        // A post taken off and published again (ADR-0155) was announced the first time: no one is notified twice.
        var first = post.PublishedAt is null;
        var announced = first && !verdict.IsHeld;
        post.Publish(time.GetUtcNow());
        // What readers are shown from now on is a version (ADR-0156); publishing again after taking off is one too.
        await PostVersions.RecordAsync(
            db, post, first ? PostVersionKind.Published : PostVersionKind.Republished, post.UpdatedAt, ct: ct);
        // The post and its events are one change (ADR-0094): search finds it from then on, and the subscribers who
        // asked for it are notified (ADR-0118).
        await outbox.Publish(new PostChanged(post.Id, post.UpdatedAt), ct);
        if (announced)
        {
            await outbox.Publish(new PostPublished(post.Id, post.BlogId, post.AuthorAccountId, post.PublishedAt!.Value), ct);
        }

        if (announced && await PostReplies.RepliedAsync(post, db, ct) is { } replied)
        {
            // The original's author is told of a reply once, at its first publication (ADR-0163).
            await outbox.Publish(replied, ct);
        }

        if (announced && PostMentions.Notified(post.Body) is { Count: > 0 } mentioned)
        {
            // The blogs the post mentions are told (ADR-0148).
            await outbox.Publish(new PostMentioned(post.Id, post.AuthorAccountId, mentioned, post.PublishedAt!.Value), ct);
        }

        await db.SaveChangesAsync(ct);
        await feed.InvalidateAsync(ct);
        return TypedResults.Ok(await ForAuthorAsync(await ViewAsync(post, db, media, blogs, legalBlocks, ct), account, held, ct));
    }

    // E07-08, ADR-0155: the author takes the published post off. It is a draft again, in «Черновики», with its address
    // and the date of its first publication; search drops it and every cached feed page goes.
    private static async Task<IResult> UnpublishAsync(
        Guid id,
        ClaimsPrincipal user,
        PostsDbContext db,
        IModuleOutbox<PostsDbContext> outbox,
        IMediaLibrary media,
        IBlogDirectory blogs,
        ILegalBlocks legalBlocks,
        FeedPageCache feed,
        TimeProvider time,
        CancellationToken ct)
    {
        if (AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        var post = await db.Posts.SingleOrDefaultAsync(p => p.Id == id, ct);
        if (ChangeProblem(post, account) is { } refused)
        {
            return refused;
        }

        if (post!.IsRepost)
        {
            // A repost is only deleted (ADR-0117).
            return ApiProblems.Conflict(RepostNotEditableCode, "A repost is only deleted.");
        }

        if (post.Status != PostStatus.Published)
        {
            return post.IsUnpublished
                ? TypedResults.Ok(await ViewAsync(post, db, media, blogs, legalBlocks, ct))
                : ApiProblems.Conflict(NotPublishedCode, "Only a published post is taken off.");
        }

        post.Unpublish(time.GetUtcNow());
        // A post taken off leaves search (ADR-0094), in the same change as the post.
        await outbox.Publish(new PostChanged(post.Id, post.UpdatedAt), ct);
        await db.SaveChangesAsync(ct);
        await feed.InvalidateAsync(ct);
        return TypedResults.Ok(await ViewAsync(post, db, media, blogs, legalBlocks, ct));
    }

    private static async Task<IResult> DeleteAsync(
        Guid id,
        ClaimsPrincipal user,
        PostsDbContext db,
        IModuleOutbox<PostsDbContext> outbox,
        FeedPageCache feed,
        TimeProvider time,
        CancellationToken ct)
    {
        if (AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        var post = await db.Posts.SingleOrDefaultAsync(p => p.Id == id, ct);
        if (ChangeProblem(post, account) is { } refused)
        {
            return refused;
        }

        var shownInFeed = post!.Status == PostStatus.Published && post.DeletedAt is null;
        post.Delete(time.GetUtcNow());
        if (shownInFeed)
        {
            // A deleted post leaves search (ADR-0094).
            await outbox.Publish(new PostChanged(post.Id, post.DeletedAt!.Value), ct);
        }

        await db.SaveChangesAsync(ct);
        if (shownInFeed)
        {
            await feed.InvalidateAsync(ct);
        }

        return TypedResults.NoContent();
    }

    private static bool IsVersionTaken(DbUpdateException e) => e.InnerException is PostgresException
    {
        SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: PostsDbContext.PostVersionIndex,
    };

    private static IResult RevisionConflict() =>
        ApiProblems.Conflict(RevisionConflictCode, "The post changed since this edit was made from it.");

    // A post no one but its author may see is not found for anyone else; a published post of another author is
    // refused.
    internal static IResult? ChangeProblem(Post? post, Guid account) =>
        post is null || !PostRules.MaySee(post, account) ? ApiProblems.NotFound(PostNotFoundCode)
        : !PostRules.MayChange(post, account) ? ApiProblems.Forbidden(NotAuthorCode, "Only the author changes a post.")
        : null;

    /// <summary>
    /// Why <paramref name="account"/>, who is not the author, does not have <paramref name="post"/> before them: not
    /// published, waiting for a moderator out of sight (ADR-0188) or blocked by law (ADR-0191); <c>null</c> when they read it.
    /// </summary>
    internal static async Task<IResult?> HiddenProblemAsync(
        Post? post, Guid account, IHeldContent held, ILegalBlocks legalBlocks, CancellationToken ct)
    {
        if (post is null || !PostRules.MaySee(post, account))
        {
            return ApiProblems.NotFound(PostNotFoundCode);
        }

        return await LegallyBlocked.ProblemAsync(legalBlocks, post.Id, post.RepostOfPostId, ct)
            ?? (await held.PostHoldAsync(post.Id, ct) == PostHold.Premoderated ? ApiProblems.NotFound(PostNotFoundCode) : null);
    }

    // The files the post and its versions name: whose they are was checked when each of them was saved (ADR-0232).
    private static async Task<IReadOnlySet<Guid>> FilesOfAsync(PostsDbContext db, Post post, CancellationToken ct)
    {
        var bodies = await db.PostVersions.AsNoTracking().Where(v => v.PostId == post.Id).Select(v => v.Body).ToListAsync(ct);
        return bodies.Append(post.Body)
            .SelectMany(b => PostImages.AllIds(JsonNode.Parse(b)!.AsObject()))
            .ToHashSet();
    }

    private static IResult? BlogProblem(BlogSummary? blog, Guid account) =>
        blog is null
            ? ApiProblems.Validation(new Dictionary<string, string[]> { ["blogId"] = ["Такого блога нет."] })
            : blog.TopicHidden
                ? ApiProblems.Forbidden(TopicHiddenCode, "Тема скрыта администрацией: в неё больше не пишут.")
            : !PostRules.MayPostIn(blog, account)
                ? ApiProblems.Forbidden(BlogForbiddenCode, "Only the owner posts in a personal blog.")
                : null;

    // Puts the cleaned document as JSON into body; a validation problem when the document is missing or does not match
    // the block schemas.
    private static IResult? CleanBody(JsonElement input, IBlockDocumentValidator validator, out string body)
    {
        body = string.Empty;
        if (input.ValueKind != JsonValueKind.Object)
        {
            return ApiProblems.Validation(new Dictionary<string, string[]> { ["body"] = ["Нужен документ из блоков."] });
        }

        var result = validator.Validate(input);
        if (result.IsValid)
        {
            body = result.Document!.ToJsonString();
            return null;
        }

        var errors = result.Errors
            .GroupBy(e => e.Path.Length == 0 ? "body" : $"body.{e.Path}", StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(e => e.Message).ToArray(), StringComparer.Ordinal);
        return ApiProblems.Validation(errors, "The body does not match the block schemas.");
    }

    // The body to store: cleaned by the block schemas, its link cards filled by the server (ADR-0144), and only pictures
    // of the account that saves it, or already in the post, in it; or the problem with it. The cards are the author's.
    private static async Task<(string Body, IResult? Problem)> SavedBodyAsync(
        JsonElement input,
        Guid account,
        Guid author,
        IBlockDocumentValidator validator,
        ILinkCards cards,
        IMediaLibrary media,
        Func<CancellationToken, Task<IReadOnlySet<Guid>>>? alreadyThere,
        CancellationToken ct)
    {
        if (CleanBody(input, validator, out var body) is { } invalid)
        {
            return (body, invalid);
        }

        var document = JsonNode.Parse(body)!.AsObject();
        var pictures = await PostLinkCards.FillAsync(document, author, cards, ct);
        body = document.ToJsonString();
        return (body, await ImageProblemAsync(
            body,
            account,
            media,
            async token => alreadyThere is null ? pictures : (await alreadyThere(token)).Union(pictures).ToHashSet(),
            ct));
    }

    // The body with the server's ids of its polls, saved under the post (ADR-0146); or the problem with them. It runs
    // after every other check, right before the post is saved, so a refused save leaves no polls behind.
    private static async Task<(string Body, IResult? Problem)> WithPollsAsync(
        string body, Guid postId, Guid account, IPostPolls polls, CancellationToken ct)
    {
        var document = JsonNode.Parse(body)!.AsObject();
        var errors = await PostPollBlocks.SaveAsync(document, postId, account, polls, ct);
        return errors.Count > 0
            ? (body, ApiProblems.Validation(errors, "The polls of the body cannot be saved."))
            : (document.ToJsonString(), null);
    }

    // The settings of publishing (ADR-0150): who may comment, missing keeping `current`, and a cover that is an image
    // the author uploaded; or the problem with them.
    private static async Task<(PostCommentPolicy Policy, IResult? Problem)> SettingsAsync(
        PostInput input, PostCommentPolicy current, Guid account, IMediaLibrary media, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var policy = current;
        if (input.Comments is { } name)
        {
            if (PostRules.CommentPolicyOf(name) is { } chosen)
            {
                policy = chosen;
            }
            else
            {
                errors["comments"] = ["Кто может комментировать — everyone, subscribers или nobody."];
            }
        }

        if (input.Cover is { } cover)
        {
            var file = await media.FindAsync(cover, ct);
            if (file is null || file.Kind != MediaFileKind.Image || file.OwnerAccountId != account)
            {
                errors["cover"] = [PostImages.NotYourCoverMessage];
            }
        }

        return (policy, errors.Count > 0 ? ApiProblems.Validation(errors, "The settings of the post are not valid.") : null);
    }

    // A picture only its author uploaded may be in a post (ADR-0049).
    private static async Task<IResult?> ImageProblemAsync(
        string body,
        Guid account,
        IMediaLibrary media,
        Func<CancellationToken, Task<IReadOnlySet<Guid>>> alreadyThere,
        CancellationToken ct) =>
        await PostImages.ProblemsAsync(JsonNode.Parse(body)!.AsObject(), account, media, ct, alreadyThere) is { Count: > 0 } problems
            ? ApiProblems.Validation(problems, "The body names pictures the author did not upload.")
            : null;

    internal static async Task<PostView> ViewAsync(
        Post post,
        PostsDbContext db,
        IMediaLibrary media,
        IBlogDirectory blogs,
        ILegalBlocks legalBlocks,
        CancellationToken ct) =>
        (await PostEmbeds.WithoutBlockedAsync(await ViewsAsync([post], db, media, blogs, ct), legalBlocks, ct))[0];

    /// <summary>
    /// <paramref name="view"/> with the mark «На проверке» (E15-23a, ADR-0183) when <paramref name="reader"/> wrote the
    /// published post and the antispam holds it for a moderator, and with the note of premoderation (E15-09, ADR-0188)
    /// when it is one of the first posts of a new account: the Moderation module answers through
    /// <see cref="IHeldContent"/>. Others never see the mark.
    /// </summary>
    internal static async Task<PostView> ForAuthorAsync(
        PostView view, Guid? reader, IHeldContent held, CancellationToken ct)
    {
        if (reader != view.AuthorAccountId || view.Status != "published")
        {
            return view;
        }

        var hold = await held.PostHoldAsync(view.Id, ct);
        return hold == PostHold.None
            ? view
            : view with { UnderReview = true, Premoderated = hold == PostHold.Premoderated };
    }

    /// <summary>
    /// The views of <paramref name="posts"/>, with the sources of all their pictures fetched at once, the blogs all
    /// their mentions name read at once (ADR-0148) and the posts they embed read at once (ADR-0160): a page costs the
    /// same queries whatever its size.
    /// </summary>
    internal static async Task<IReadOnlyList<PostView>> ViewsAsync(
        IReadOnlyList<Post> posts, PostsDbContext db, IMediaLibrary media, IBlogDirectory blogs, CancellationToken ct)
    {
        var bodies = posts.Select(p => JsonNode.Parse(p.Body)!.AsObject()).ToList();
        // The card of the original a reply answers is read with the embedded posts, by the same rules (ADR-0163).
        var embeds = bodies.Select((b, i) => PostEmbeds.IdsOf(b)
            .Concat(posts[i].ReplyToPostId is { } original ? [original] : [])
            .Distinct()
            .ToList()).ToList();
        var embedded = await PostEmbeds.RowsAsync([.. embeds.SelectMany(e => e).Distinct()], db, ct);
        var sources = await PostImages.SourcesAsync(bodies, media, ct);
        var previews = await PostImages.PreviewsAsync(bodies, media, ct);
        var loops = await PostImages.LoopsAsync(bodies, media, ct);
        // The cover of each post or else its first picture: the picture of a link to it (ADR-0207).
        var pictures = posts.Select(PostEmbeds.ImageOf).ToList();
        var covers = await PostImages.CoversAsync(
            pictures
                .Concat(embedded.Values.Where(p => p.Status == PostStatus.Published).Select(PostEmbeds.ImageOf))
                .OfType<Guid>(),
            media,
            ct);
        var mentioned = bodies.Select(PostMentions.OfBody).ToList();
        var ids = mentioned.SelectMany(m => m).Concat(embedded.Values.Select(p => p.BlogId)).Distinct().ToList();
        var owners = embedded.Values.Select(p => p.AuthorAccountId)
            .Concat(posts.Select(p => p.CoAuthorAccountId).OfType<Guid>())
            .Distinct()
            .ToList();
        var found = ids.Count + owners.Count == 0 ? [] : await blogs.CardsAsync(ids, owners, ct);
        var blogsById = found.DistinctBy(c => c.Id).ToDictionary(c => c.Id);
        var personalByOwner = found
            .Where(c => c.Kind == BlogKind.Personal && c.OwnerAccountId is not null)
            .GroupBy(c => c.OwnerAccountId!.Value)
            .ToDictionary(g => g.Key, g => g.First());
        var cards = blogsById.ToDictionary(c => c.Key, c => new PostMentionView(c.Key, c.Value.Name, c.Value.Nickname));
        var embeddedCards = embedded.ToDictionary(
            e => e.Key, e => PostEmbeds.Card(e.Value, blogsById, personalByOwner, covers));
        return
        [
            .. posts.Select((post, i) => View(
                post,
                bodies[i],
                sources,
                previews,
                loops,
                mentioned[i].Where(cards.ContainsKey).ToDictionary(id => id, id => cards[id]),
                post.CoverMediaId is { } cover ? covers.GetValueOrDefault(cover) : null,
                embeds[i].Where(embeddedCards.ContainsKey).ToDictionary(id => id, id => embeddedCards[id]),
                pictures[i] is { } picture ? covers.GetValueOrDefault(picture)?.OpenGraphImage : null,
                post.CoAuthorAccountId is { } coAuthor ? personalByOwner.GetValueOrDefault(coAuthor) : null)),
        ];
    }

    private static PostView View(
        Post post,
        JsonObject body,
        IReadOnlyDictionary<Guid, IReadOnlyList<ImageSource>> sources,
        IReadOnlyDictionary<Guid, ImagePreview> previews,
        IReadOnlyDictionary<Guid, ImageLoop> loops,
        IReadOnlyDictionary<Guid, PostMentionView> mentions,
        PostCoverView? cover,
        IReadOnlyDictionary<Guid, EmbeddedPostView> embedded,
        Uri? openGraphImage,
        BlogCard? coAuthor) => new(
        post.Id,
        post.BlogId,
        post.AuthorAccountId,
        post.Title,
        PostSlug.From(post.Title),
        body,
        post.Status == PostStatus.Published ? "published" : "draft",
        post.Origin == PostOrigin.Telegram ? "telegram" : "native",
        post.Source is { } source ? new PostSourceView(source.Channel, source.Message, source.Url?.AbsoluteUri) : null,
        post.CreatedAt,
        post.UpdatedAt,
        post.PublishedAt,
        PostImages.MediaIds(body)
            .Select(m => m.MediaId)
            .Distinct()
            .Where(sources.ContainsKey)
            .ToDictionary(id => id, id => sources[id]),
        PostImages.MediaIds(body)
            .Select(m => m.MediaId)
            .Distinct()
            .Where(previews.ContainsKey)
            .ToDictionary(id => id, id => previews[id]),
        mentions,
        post.ViewCount,
        post.RepostOfPostId,
        post.RepostText,
        post.PinnedAt,
        post.Revision,
        cover,
        PostRules.CommentPolicyNames[post.CommentPolicy],
        ReadingTime.Minutes(body),
        post.EditedAt,
        embedded,
        post.ReplyToPostId,
        PostImages.MediaIds(body)
            .Select(m => m.MediaId)
            .Distinct()
            .Where(loops.ContainsKey)
            .ToDictionary(id => id, id => loops[id]),
        Editorial: post.EditorialAt is not null,
        HomePinned: post.HomePinnedAt is not null,
        ModerationWarning: post.ModerationWarning,
        OpenGraphImage: openGraphImage,
        NoIndex: post.NoIndex,
        CoAuthorAccountId: post.CoAuthorAccountId,
        CoAuthor: coAuthor is null ? null : FeedPostViews.View(coAuthor));

    // The account of a signed-in request: the sub claim of the access token (FR-ID-2).
    internal static Guid? AccountOf(ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true
        && Guid.TryParse((user.FindFirst("sub") ?? user.FindFirst(ClaimTypes.NameIdentifier))?.Value, out var id)
            ? id
            : null;
}
