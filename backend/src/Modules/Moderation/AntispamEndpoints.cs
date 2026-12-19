using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Platform.Http.Pagination;
using Platform.Http.Problems;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Media.Contracts;
using Platform.Modules.Moderation.Contracts;

namespace Platform.Modules.Moderation;

/// <summary>An item of the review queue.</summary>
/// <param name="Id">The item.</param>
/// <param name="ContentKind">
/// <c>post</c>, <c>comment</c>, <c>image</c>, or <c>message</c> for a mailing in private messages (E13-09, ADR-0218).
/// </param>
/// <param name="ContentId">The post, the comment or the image; for a mailing, an id of its sender and text.</param>
/// <param name="PostId">The post itself, or the one the comment is under; an empty id for the other kinds.</param>
/// <param name="AuthorAccountId">The author; an empty id for a guest comment, which has no account (ADR-0173).</param>
/// <param name="Excerpt">The beginning of the text, up to 1000 characters.</param>
/// <param name="Reasons">What the antispam matched, such as <c>stop_word: казино</c> or <c>insult: дебил*</c>.</param>
/// <param name="Held">
/// Whether the content waits hidden; <c>false</c> for content only flagged (#540, ADR-0181), which is visible meanwhile.
/// </param>
/// <param name="Status"><c>pending</c>, <c>approved</c>, <c>hidden</c> or <c>rejected</c>.</param>
/// <param name="CreatedAt">When it was queued.</param>
/// <param name="DecidedBy">The moderator who decided; <c>null</c> while pending.</param>
/// <param name="DecidedAt">When it was decided; <c>null</c> while pending.</param>
/// <param name="Mailing">The numbers of a mailing in private messages; <c>null</c> for other content.</param>
public sealed record ReviewItemView(
    Guid Id,
    string ContentKind,
    Guid ContentId,
    Guid PostId,
    Guid AuthorAccountId,
    string Excerpt,
    IReadOnlyList<string> Reasons,
    bool Held,
    string Status,
    DateTimeOffset CreatedAt,
    Guid? DecidedBy,
    DateTimeOffset? DecidedAt,
    ReviewMailingView? Mailing);

/// <summary>
/// How far a mailing in private messages went before it was refused (E13-09, ADR-0218). Who got it is not told.
/// </summary>
/// <param name="Recipients">How many people got the text.</param>
/// <param name="FirstSentAt">When the first of them got it.</param>
/// <param name="LastSentAt">When the last of them got it.</param>
public sealed record ReviewMailingView(int Recipients, DateTimeOffset FirstSentAt, DateTimeOffset LastSentAt);

/// <summary>The author of an item of the review queue as the moderator sees them (#162, ADR-0177).</summary>
/// <param name="Id">The account.</param>
/// <param name="CreatedAt">When the account was made; <c>null</c> when it is gone.</param>
/// <param name="Profile">Its public profile; <c>null</c> while it has no personal blog.</param>
/// <param name="Bans">The kinds of the bans that hold on it now.</param>
/// <param name="History">
/// Its latest lines in the moderators' journal, newest first: sanctions of its posts, bans, queue decisions.
/// </param>
/// <param name="Decisions">
/// How its earlier items of the queue were decided: the count of <c>approved</c>, <c>hidden</c> and <c>rejected</c>.
/// </param>
public sealed record ReviewAuthorView(
    Guid Id,
    DateTimeOffset? CreatedAt,
    AccountProfileView? Profile,
    IReadOnlyList<string> Bans,
    IReadOnlyList<JournalEntryView> History,
    IReadOnlyDictionary<string, int> Decisions);

/// <summary>An item of the review queue on the moderator's screen (#162, ADR-0177).</summary>
/// <param name="Item">The item.</param>
/// <param name="Text">
/// The whole text the antispam checked: a post's title and blocks as plain text, a comment's text. Plain text, never
/// markup to render.
/// </param>
/// <param name="Author">The author's context; <c>null</c> for a guest comment, which has no account.</param>
/// <param name="Image">
/// The image of an item of the kind <c>image</c> (E15-19, ADR-0187), held or not, for the moderator only: a
/// <c>data:image/webp</c> address of a scaled-down copy. <c>null</c> for other items and for an image that is
/// gone or cannot be decoded.
/// </param>
public sealed record ReviewItemCardView(ReviewItemView Item, string Text, ReviewAuthorView? Author, string? Image = null);

/// <summary>An entry of a list of the antispam.</summary>
/// <param name="Id">The entry.</param>
/// <param name="List">
/// <c>stop_word</c>, <c>spam_domain</c>, <c>shortener</c>, <c>profanity</c>, <c>insult</c> or <c>profanity_allow</c>.
/// </param>
/// <param name="Value">The value as it was typed.</param>
/// <param name="Normalized">The value the content is matched against.</param>
/// <param name="AddedBy">The admin who added it.</param>
/// <param name="AddedAt">When it was added.</param>
public sealed record SpamListEntryView(
    Guid Id, string List, string Value, string Normalized, Guid AddedBy, DateTimeOffset AddedAt);

/// <summary>A list of the antispam with its action and entries.</summary>
/// <param name="List">
/// <c>stop_word</c>, <c>spam_domain</c>, <c>shortener</c>, <c>profanity</c> (obscene words), <c>insult</c> (insults and
/// rude words) or <c>profanity_allow</c> (the exceptions of the vocabulary filter, ADR-0173).
/// </param>
/// <param name="Action"><c>reject</c> or <c>review</c>; <c>null</c> for <c>profanity_allow</c>, which has none.</param>
/// <param name="Entries">The entries, newest first.</param>
/// <param name="BuiltIn">
/// The values known without an entry: the built-in shorteners, and the built-in patterns of the vocabulary filter;
/// empty for the other lists.
/// </param>
public sealed record SpamListView(
    string List, string? Action, IReadOnlyList<SpamListEntryView> Entries, IReadOnlyList<string> BuiltIn);

/// <summary>A value to add to a list.</summary>
/// <param name="Value">
/// A word or a phrase (a final <c>*</c> matches the start of the last word), a domain, or for the vocabulary filter a
/// pattern of one word (<c>слово</c>, <c>корень*</c>, <c>*корень</c>, <c>*корень*</c>), up to 200 characters.
/// </param>
public sealed record SpamListEntryRequest(string? Value);

/// <summary>The action of a list.</summary>
/// <param name="Action"><c>reject</c>, <c>review</c> or <c>flag</c>.</param>
public sealed record SpamListActionRequest(string? Action);

/// <summary>
/// The API of the antispam (E15-08, ADR-0172), in the group of the moderation API. The review queue
/// (<c>GET /api/v1/moderation/review</c>, <c>POST …/review/{id}/approve</c>, <c>…/hide</c>, <c>…/reject</c> and
/// <c>…/restore</c>) is behind
/// <c>review.queue</c>; the lists (<c>GET /api/v1/moderation/antispam</c>, <c>POST</c> and <c>DELETE</c> of
/// <c>…/antispam/{list}/entries</c>, <c>PUT …/antispam/settings/{list}</c>) behind <c>antispam.manage</c>, an admin's.
/// </summary>
public static class AntispamEndpoints
{
    public const string ReviewNotFoundCode = "moderation.review_not_found";
    public const string ReviewDecidedCode = "moderation.review_decided";
    public const string ReviewNotApplicableCode = "moderation.review_not_applicable";
    public const string UnknownListCode = "moderation.unknown_list";
    public const string EntryExistsCode = "moderation.spam_entry_exists";
    public const string EntryNotFoundCode = "moderation.spam_entry_not_found";

    /// <summary>The lines of the author's journal history an item card shows.</summary>
    public const int AuthorHistoryLines = 10;

    /// <summary>The window of the queue's pace by default, in days.</summary>
    public const int DefaultStatsDays = 7;

    /// <summary>The widest window of the queue's pace, in days.</summary>
    public const int MaxStatsDays = 90;

    public static void Map(RouteGroupBuilder moderation)
    {
        ArgumentNullException.ThrowIfNull(moderation);
        moderation.MapGet("/review", ListReviewAsync)
            .RequireAuthorization(Permissions.Policy(Permissions.ReviewQueue))
            .Produces<CursorPage<ReviewItemView>>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithName("ListReviewItems")
            .WithSummary("Lists the review queue of the antispam by pages: the pending items oldest first, or the decided ones");
        moderation.MapPost("/review/{id:guid}/approve", (
                Guid id, ClaimsPrincipal user, AntispamReview queue, CancellationToken ct) =>
                DecideAsync(queue.ApproveAsync(id, AccountOf(user), ct)))
            .RequireAuthorization(Permissions.Policy(Permissions.ReviewQueue))
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("ApproveReviewItem")
            .WithSummary("Approves an item of the review queue: the post returns to the feeds, the comment is shown");
        moderation.MapPost("/review/{id:guid}/reject", (
                Guid id, ClaimsPrincipal user, AntispamReview queue, CancellationToken ct) =>
                DecideAsync(queue.RejectAsync(id, AccountOf(user), ct)))
            .RequireAuthorization(Permissions.Policy(Permissions.ReviewQueue))
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("RejectReviewItem")
            .WithSummary("Rejects an item of the review queue: the post is deleted for spam, the comment deleted");
        moderation.MapPost("/review/{id:guid}/hide", (
                Guid id, ClaimsPrincipal user, AntispamReview queue, CancellationToken ct) =>
                DecideAsync(queue.HideAsync(id, AccountOf(user), ct)))
            .RequireAuthorization(Permissions.Policy(Permissions.ReviewQueue))
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("HideReviewItem")
            .WithSummary("Hides an item of the review queue: a post goes to the author's drafts, a held comment stays hidden");
        moderation.MapPost("/review/{id:guid}/restore", (
                Guid id, ClaimsPrincipal user, AntispamReview queue, CancellationToken ct) =>
                RestoreAsync(queue.RestoreAsync(id, AccountOf(user), ct)))
            .RequireAuthorization(Permissions.Policy(Permissions.ReviewQueue))
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("RestoreReviewItem")
            .WithSummary("Returns a comment the review queue hid: it is shown, the journal records it and the author is told");
        moderation.MapGet("/review/{id:guid}", CardAsync)
            .RequireAuthorization(Permissions.Policy(Permissions.ReviewQueue))
            .Produces<ReviewItemCardView>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetReviewItem")
            .WithSummary("Answers an item of the review queue with its whole text and the context of its author");
        moderation.MapGet("/review/stats", StatsAsync)
            .RequireAuthorization(Permissions.Policy(Permissions.ReviewQueue))
            .Produces<ReviewStats>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithName("GetReviewStats")
            .WithSummary("Answers the pace of the review queue: what waits, and the average time to a decision");
        moderation.MapGet("/antispam", ListsAsync)
            .RequireAuthorization(Permissions.Policy(Permissions.AntispamManage))
            .Produces<SpamListView[]>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithName("ListSpamLists")
            .WithSummary("Lists the lists of the antispam with their actions and entries");
        moderation.MapPost("/antispam/{list}/entries", AddAsync)
            .RequireAuthorization(Permissions.Policy(Permissions.AntispamManage))
            .Produces<SpamListEntryView>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("AddSpamListEntry")
            .WithSummary("Adds a stop word or phrase, a spam domain or a link shortener to its list");
        moderation.MapDelete("/antispam/{list}/entries/{id:guid}", RemoveAsync)
            .RequireAuthorization(Permissions.Policy(Permissions.AntispamManage))
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("RemoveSpamListEntry")
            .WithSummary("Removes an entry from a list of the antispam");
        moderation.MapPut("/antispam/settings/{list}", SetActionAsync)
            .RequireAuthorization(Permissions.Policy(Permissions.AntispamManage))
            .Produces(StatusCodes.Status204NoContent)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("SetSpamListAction")
            .WithSummary("Sets what a match of a list does: reject the content or send it to review");
    }

    private static async Task<IResult> ListReviewAsync(
        string? status, [AsParameters] PageQuery page, AntispamReview queue, CancellationToken ct)
    {
        var wanted = status ?? ReviewStatuses.Pending;
        if (wanted != ReviewStatuses.Pending && !ReviewStatuses.Decided.Contains(wanted))
        {
            return ApiProblems.Validation(new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["status"] = ["pending, approved, hidden или rejected."],
            });
        }

        var request = page.ToRequest<ReviewCursor>();
        (DateTimeOffset, Guid)? after = request.After switch
        {
            null => null,
            { Status: var s } cursor when s == wanted => (cursor.At, cursor.Id),
            _ => throw new ApiProblemException(StatusCodes.Status400BadRequest, ApiErrorCodes.InvalidCursor,
                "Invalid cursor", "The cursor belongs to another status. Start again without a cursor."),
        };
        var fetched = await queue.ListAsync(wanted, after, request.FetchCount, ct);
        var listed = request.ToPage(fetched, i => new ReviewCursor(wanted, AtOf(i), i.Id));
        return TypedResults.Ok(new CursorPage<ReviewItemView>([.. listed.Items.Select(View)], listed.NextCursor));
    }

    private static ReviewItemView View(ReviewItem i) => new(
        i.Id, i.ContentKind, i.ContentId, i.PostId, i.AuthorAccountId, i.Excerpt, i.Reasons, i.Held, i.Status, i.CreatedAt,
        i.DecidedBy, i.DecidedAt,
        i is { Recipients: { } recipients, FirstSentAt: { } first, LastSentAt: { } last }
            ? new ReviewMailingView(recipients, first, last)
            : null);

    private static async Task<IResult> CardAsync(
        Guid id,
        AntispamReview queue,
        IAccountDirectory directory,
        IBlogDirectory blogs,
        AccountBans bans,
        PostSanctions sanctions,
        IMediaModeration media,
        CancellationToken ct)
    {
        if (await queue.FindAsync(id, ct) is not { } item)
        {
            return ApiProblems.NotFound(ReviewNotFoundCode, "There is no such item in the review queue.");
        }

        var text = item.Text.Length > 0 ? item.Text : item.Excerpt;
        if (item.AuthorAccountId == SpamCheckRequest.GuestAuthor)
        {
            return TypedResults.Ok(new ReviewItemCardView(View(item), text, null));
        }

        var image = item.ContentKind == SpamContentKinds.Image ? await media.ReviewImageAsync(item.ContentId, ct) : null;
        var author = item.AuthorAccountId;
        var account = (await directory.FindAsync([author], ct)).SingleOrDefault();
        var cards = await blogs.CardsAsync([], [author], ct);
        var card = cards.FirstOrDefault(c => c.Kind == BlogKind.Personal && c.OwnerAccountId == author);
        var holding = await bans.HoldingAsync(author, ct);
        var journal = await sanctions.JournalAsync(null, author, AuthorHistoryLines, ct);
        var tally = await queue.TallyAsync(author, item.Id, ct);
        return TypedResults.Ok(new ReviewItemCardView(
            View(item),
            text,
            new ReviewAuthorView(
                author,
                account?.CreatedAt,
                card is null ? null : new AccountProfileView(card.Id, card.Name, card.Nickname, card.AvatarSources),
                [.. holding.Select(b => b.Kind).Distinct().Order(StringComparer.Ordinal)],
                [.. journal.Select(ModerationEndpoints.View)],
                tally),
            image));
    }

    private static async Task<IResult> StatsAsync(int? days, AntispamReview queue, CancellationToken ct)
    {
        var window = days ?? DefaultStatsDays;
        if (window is < 1 or > MaxStatsDays)
        {
            return ApiProblems.Validation(new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["days"] = [$"От 1 до {MaxStatsDays}."],
            });
        }

        return TypedResults.Ok(await queue.StatsAsync(window, ct));
    }

    // The moment a page of the status is ordered by.
    private static DateTimeOffset AtOf(ReviewItem item) =>
        item.Status == ReviewStatuses.Pending ? item.CreatedAt : item.DecidedAt ?? item.CreatedAt;

    private static async Task<IResult> DecideAsync(Task<ReviewOutcome> decision) => await decision switch
    {
        ReviewOutcome.Done => TypedResults.NoContent(),
        ReviewOutcome.NotFound => ApiProblems.NotFound(ReviewNotFoundCode, "There is no such item in the review queue."),
        ReviewOutcome.NotApplicable => ApiProblems.Conflict(
            ReviewNotApplicableCode, "The item cannot be hidden: a flagged comment is deleted, an image or a mailing is approved or rejected."),
        _ => ApiProblems.Conflict(ReviewDecidedCode, "The item was decided already."),
    };

    private static async Task<IResult> RestoreAsync(Task<ReviewOutcome> restoring) => await restoring switch
    {
        ReviewOutcome.Done => TypedResults.NoContent(),
        ReviewOutcome.NotFound => ApiProblems.NotFound(ReviewNotFoundCode, "There is no such item in the review queue."),
        ReviewOutcome.NotApplicable => ApiProblems.Conflict(
            ReviewNotApplicableCode, "Only a comment the queue hid is returned here; a hidden post is returned from its sanctions."),
        _ => ApiProblems.Conflict(ReviewDecidedCode, "The comment was returned already."),
    };

    private static async Task<IResult> ListsAsync(AntispamLists lists, CancellationToken ct)
    {
        var entries = await lists.EntriesAsync(ct);
        var actions = await lists.ActionsAsync(ct);
        return TypedResults.Ok(SpamLists.All.Select(list => new SpamListView(
            list,
            actions[list],
            [.. entries.Where(e => e.List == list).Select(View)],
            BuiltIn(list))).ToList());
    }

    private static async Task<IResult> AddAsync(
        string list, SpamListEntryRequest request, ClaimsPrincipal user, AntispamLists lists, CancellationToken ct)
    {
        if (!SpamLists.All.Contains(list))
        {
            return UnknownList();
        }

        var (outcome, entry) = await lists.AddAsync(list, request.Value ?? string.Empty, AccountOf(user), ct);
        return outcome switch
        {
            SpamEntryOutcome.Done => TypedResults.Created($"/api/v1/moderation/antispam/{list}/entries", View(entry!)),
            SpamEntryOutcome.AlreadyListed => ApiProblems.Conflict(EntryExistsCode, "The value is in the list already."),
            _ => ApiProblems.Validation(new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["value"] = [list switch
                {
                    SpamLists.StopWord => $"Слово или фраза до {SpamText.EntryMaxLength} символов.",
                    _ when SpamLists.IsLexicon(list) =>
                        "Одно слово из букв, не короче двух: слово, корень*, *корень или *корень*.",
                    _ => "Домен, например spam.example.",
                }],
            }),
        };
    }

    private static async Task<IResult> RemoveAsync(
        string list, Guid id, ClaimsPrincipal user, AntispamLists lists, CancellationToken ct)
    {
        if (!SpamLists.All.Contains(list))
        {
            return UnknownList();
        }

        return await lists.RemoveAsync(list, id, AccountOf(user), ct)
            ? TypedResults.NoContent()
            : ApiProblems.NotFound(EntryNotFoundCode, "There is no such entry in the list.");
    }

    private static async Task<IResult> SetActionAsync(
        string list, SpamListActionRequest request, ClaimsPrincipal user, AntispamLists lists, CancellationToken ct)
    {
        if (!SpamLists.All.Contains(list))
        {
            return UnknownList();
        }

        if (!SpamLists.HasAction(list))
        {
            return ApiProblems.Validation(new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["action"] = ["У списка исключений нет действия."],
            });
        }

        if (request.Action is not { } action || !SpamActions.All.Contains(action))
        {
            return ApiProblems.Validation(new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["action"] = ["reject или review."],
            });
        }

        await lists.SetActionAsync(list, action, AccountOf(user), ct);
        return TypedResults.NoContent();
    }

    private static IResult UnknownList() =>
        ApiProblems.NotFound(UnknownListCode, $"There is no such list: {string.Join(", ", SpamLists.All)}.");

    private static IReadOnlyList<string> BuiltIn(string list) => list switch
    {
        SpamLists.Shortener => SpamText.BuiltInShorteners,
        SpamLists.Profanity => [.. LexiconSet.BuiltIn.Obscene.Select(p => p.ToString())],
        SpamLists.Insult => [.. LexiconSet.BuiltIn.Insults.Select(p => p.ToString())],
        SpamLists.ProfanityAllow => [.. LexiconSet.BuiltIn.Allowed.Select(p => p.ToString())],
        _ => [],
    };

    private static SpamListEntryView View(SpamListEntry e) =>
        new(e.Id, e.List, e.Value, e.Normalized, e.AddedBy, e.AddedAt);

    // The policy let only a signed-in account with the right through.
    private static Guid AccountOf(ClaimsPrincipal user) =>
        Guid.Parse((user.FindFirst("sub") ?? user.FindFirst(ClaimTypes.NameIdentifier))!.Value);
}

/// <summary>The cursor of the review queue: the status it lists and the moment and the id of the last item.</summary>
internal sealed record ReviewCursor(string Status, DateTimeOffset At, Guid Id);
