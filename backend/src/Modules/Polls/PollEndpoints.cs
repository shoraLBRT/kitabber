using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Platform.Http;
using Platform.Http.Pagination;
using Platform.Http.Problems;
using Platform.Http.RateLimiting;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Media.Contracts;
using Platform.Modules.Posts.Contracts;

namespace Platform.Modules.Polls;

/// <summary>A poll as one reader sees it (ADR-0146).</summary>
/// <param name="Id">The poll, as its block in the post names it.</param>
/// <param name="Anonymous">No one may see who voted for what; the list of voters is closed.</param>
/// <param name="Multiple">A voter may pick more than one option.</param>
/// <param name="Mine">The options the reader picked; empty for a guest and for a reader who has not voted.</param>
/// <param name="Results">The counts; <c>null</c> until the reader votes, except for the post's author.</param>
public sealed record PollView(
    Guid Id, bool Anonymous, bool Multiple, IReadOnlyList<Guid> Mine, PollResults? Results);

/// <summary>A vote: the options picked, one unless the poll is multiple-choice.</summary>
public sealed record VoteInput(IReadOnlyList<Guid>? Options);

/// <summary>A row of the list of voters of an option: the person by their personal blog (ADR-0146, as ADR-0129).</summary>
/// <param name="BlogId">The person's personal blog: the row leads to it.</param>
/// <param name="Name">Its name; <c>null</c> until the owner sets it.</param>
/// <param name="Nickname">Its short address without <c>@</c>; <c>null</c> while it has none.</param>
/// <param name="AvatarSources">The avatar for every screen density (ADR-0040); empty when there is no avatar.</param>
public sealed record PollVoterCard(Guid BlogId, string? Name, string? Nickname, IReadOnlyList<ImageSource> AvatarSources);

/// <summary>The position after the last row of a page of voters: when that vote was cast and by whom.</summary>
public sealed record PollVoterCursor(DateTimeOffset VotedAt, Guid AccountId);

/// <summary>
/// <c>/api/v1/polls/{id}</c> (E05-16, FR-EDITOR, ADR-0146): a poll of a published post, a vote in it, a change of the
/// vote and its removal, and who voted for an option. One account has one vote in a poll — the key of the table holds
/// it — and a new vote replaces the old one. The counts come to a reader once they have voted, and to the post's author;
/// in an anonymous poll no one, the author included, gets the list of voters.
/// </summary>
public sealed class PollEndpoints : IApiEndpoints
{
    public const string NotFoundCode = "polls.not_found";
    public const string SignInRequiredCode = "polls.sign_in_required";
    public const string AnonymousCode = "polls.anonymous";
    public const string ResultsHiddenCode = "polls.results_hidden";
    public const string VoteConflictCode = "polls.vote_conflict";

    public void MapV1(IEndpointRouteBuilder v1)
    {
        var polls = v1.MapGroup("/polls/{id:guid}").WithTags("Polls");
        polls.MapGet("/", GetAsync)
            .Produces<PollView>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetPoll")
            .WithSummary("A poll of a published post: the reader's vote, and the counts once they voted or wrote the post");
        polls.MapPut("/vote", VoteAsync)
            .RequiresUnrestrictedAccount()
            .RequireAuthorization()
            .WithRateLimit(PollsSettings.VotePolicy)
            .Produces<PollView>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("VoteInPoll")
            .WithSummary("Casts the reader's one vote in a poll, or replaces the vote they cast before");
        polls.MapDelete("/vote", RetractAsync)
            .AllowedWhileRestricted("Retracting one's own vote removes it.")
            .RequireAuthorization()
            .WithRateLimit(PollsSettings.VotePolicy)
            .Produces<PollView>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("RetractPollVote")
            .WithSummary("Takes back the reader's vote in a poll; nothing to take back is no error");
        polls.MapGet("/voters", VotersAsync)
            .RequireAuthorization()
            .Produces<CursorPage<PollVoterCard>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetPollVoters")
            .WithSummary("Who voted for an option of a poll that is not anonymous, the newest votes first");
    }

    private static async Task<IResult> GetAsync(
        Guid id, ClaimsPrincipal user, PollsDbContext db, IPostDirectory posts, IBlogDirectory blogs, CancellationToken ct)
    {
        var account = AccountOf(user);
        var (poll, problem) = await FindAsync(db, id, account, posts, blogs, ct);
        return problem ?? TypedResults.Ok(await ViewAsync(db, poll!, account, ct));
    }

    private static async Task<IResult> VoteAsync(
        Guid id,
        VoteInput input,
        ClaimsPrincipal user,
        PollsDbContext db,
        IPostDirectory posts,
        IBlogDirectory blogs,
        TimeProvider time,
        CancellationToken ct)
    {
        if (AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        var (poll, problem) = await FindAsync(db, id, account, posts, blogs, ct);
        if (problem is not null)
        {
            return problem;
        }

        if (PollRules.VoteProblem(poll!, input.Options) is { } invalid)
        {
            return ApiProblems.Validation(
                new Dictionary<string, string[]>(StringComparer.Ordinal) { ["options"] = [invalid] }, invalid);
        }

        // The old vote and the new one are one change. Two first votes of one account at the same moment meet at the
        // key of the table, and one of them is refused (ADR-0146).
        var now = time.GetUtcNow();
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            await db.Ballots.Where(b => b.PollId == id && b.AccountId == account).ExecuteDeleteAsync(ct);
            db.Ballots.Add(new Ballot
            {
                PollId = id,
                AccountId = account,
                VotedAt = now,
                Choices = [.. input.Options!.Select(o => new BallotChoice { PollId = id, AccountId = account, OptionId = o, VotedAt = now })],
            });
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return ApiProblems.Conflict(VoteConflictCode, "Another vote of this account was being cast at the same moment.");
        }

        db.ChangeTracker.Clear();
        return TypedResults.Ok(await ViewAsync(db, poll!, account, ct));
    }

    private static async Task<IResult> RetractAsync(
        Guid id, ClaimsPrincipal user, PollsDbContext db, IPostDirectory posts, IBlogDirectory blogs, CancellationToken ct)
    {
        if (AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        var (poll, problem) = await FindAsync(db, id, account, posts, blogs, ct);
        if (problem is not null)
        {
            return problem;
        }

        await db.Ballots.Where(b => b.PollId == id && b.AccountId == account).ExecuteDeleteAsync(ct);
        return TypedResults.Ok(await ViewAsync(db, poll!, account, ct));
    }

    private static async Task<IResult> VotersAsync(
        Guid id,
        Guid? option,
        [AsParameters] PageQuery query,
        ClaimsPrincipal user,
        PollsDbContext db,
        IPostDirectory posts,
        IBlogDirectory blogs,
        CancellationToken ct)
    {
        if (AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        var page = query.ToRequest<PollVoterCursor>();
        var (poll, problem) = await FindAsync(db, id, account, posts, blogs, ct);
        if (problem is not null)
        {
            return problem;
        }

        // An anonymous poll names no voter to anyone, its author included (ADR-0146).
        if (poll!.Anonymous)
        {
            return ApiProblems.Forbidden(AnonymousCode, "Опрос анонимный: кто как голосовал, не видно никому.");
        }

        // Who voted for what tells the counts, so the list follows them: a voter and the author see it.
        var voted = await db.Ballots.AnyAsync(b => b.PollId == id && b.AccountId == account, ct);
        if (!PollRules.MaySeeResults(poll, account, voted))
        {
            return ApiProblems.Forbidden(ResultsHiddenCode, "Проголосуйте, чтобы увидеть результаты.");
        }

        if (option is not { } optionId || poll.Options.All(o => o.Id != optionId))
        {
            return ApiProblems.Validation(
                new Dictionary<string, string[]>(StringComparer.Ordinal) { ["option"] = ["Must be an option of this poll."] },
                "The list needs an option of this poll.");
        }

        return TypedResults.Ok(await VoterPageAsync(db, blogs, id, optionId, page, ct));
    }

    // The poll and the problem with it: unknown, its post not published (a draft, deleted, unknown), or a post the author
    // shows only to signed-in readers asked about by a guest (ADR-0128 §4).
    private static async Task<(Poll? Poll, IResult? Problem)> FindAsync(
        PollsDbContext db, Guid id, Guid? account, IPostDirectory posts, IBlogDirectory blogs, CancellationToken ct)
    {
        var poll = await db.Polls.AsNoTracking().Include(p => p.Options).SingleOrDefaultAsync(p => p.Id == id, ct);
        if (poll is null || await posts.FindPublishedAsync(poll.PostId, ct) is null)
        {
            return (null, ApiProblems.NotFound(NotFoundCode));
        }

        if (account is null && (await blogs.GuestPrivacyAsync(ct)).AuthorsHiddenFromGuests.Contains(poll.AuthorAccountId))
        {
            return (null, ApiProblems.Forbidden(SignInRequiredCode, "Автор показывает посты только вошедшим."));
        }

        return (poll, null);
    }

    private static async Task<PollView> ViewAsync(PollsDbContext db, Poll poll, Guid? account, CancellationToken ct)
    {
        var mine = account is { } reader
            ? await db.BallotChoices.AsNoTracking()
                .Where(c => c.PollId == poll.Id && c.AccountId == reader)
                .Select(c => c.OptionId)
                .ToListAsync(ct)
            : [];
        var voted = account is { } voter && await db.Ballots.AnyAsync(b => b.PollId == poll.Id && b.AccountId == voter, ct);
        PollResults? results = null;
        if (PollRules.MaySeeResults(poll, account, voted))
        {
            var voters = await db.Ballots.CountAsync(b => b.PollId == poll.Id, ct);
            var counts = await db.BallotChoices.AsNoTracking()
                .Where(c => c.PollId == poll.Id)
                .GroupBy(c => c.OptionId)
                .Select(g => new { Option = g.Key, Votes = g.Count() })
                .ToDictionaryAsync(g => g.Option, g => g.Votes, ct);
            results = PollRules.Results(poll, voters, counts);
        }

        // The reader's options in the order of the poll.
        var order = poll.Options.ToDictionary(o => o.Id, o => o.Position);
        return new PollView(
            poll.Id, poll.Anonymous, poll.Multiple, [.. mine.OrderBy(o => order.GetValueOrDefault(o))], results);
    }

    // The newest votes first; among equal moments the larger account first, so the order is complete (ADR-0006).
    private static async Task<CursorPage<PollVoterCard>> VoterPageAsync(
        PollsDbContext db, IBlogDirectory blogs, Guid pollId, Guid optionId, PageRequest<PollVoterCursor> page, CancellationToken ct)
    {
        var rows = db.BallotChoices.AsNoTracking().Where(c => c.PollId == pollId && c.OptionId == optionId);
        if (page.After is { } after)
        {
            rows = rows.Where(c => EF.Functions.LessThan(
                ValueTuple.Create(c.VotedAt, c.AccountId), ValueTuple.Create(after.VotedAt, after.AccountId)));
        }

        var fetched = await rows
            .OrderByDescending(c => c.VotedAt).ThenByDescending(c => c.AccountId)
            .Select(c => new Row { AccountId = c.AccountId, VotedAt = c.VotedAt })
            .Take(page.FetchCount)
            .ToListAsync(ct);
        var rowsPage = page.ToPage(fetched, r => new PollVoterCursor(r.VotedAt, r.AccountId));

        // Every account has a personal blog from its creation (ADR-0099 §3); one without it has nothing to show, and
        // the cursor still moves past it.
        var cards = (await blogs.CardsAsync([], [.. rowsPage.Items.Select(r => r.AccountId)], ct))
            .Where(c => c.Kind == BlogKind.Personal && c.OwnerAccountId is not null)
            .ToDictionary(c => c.OwnerAccountId!.Value);
        return new CursorPage<PollVoterCard>(
            [
                .. rowsPage.Items
                    .Where(r => cards.ContainsKey(r.AccountId))
                    .Select(r => new PollVoterCard(
                        cards[r.AccountId].Id,
                        cards[r.AccountId].Name,
                        cards[r.AccountId].Nickname,
                        cards[r.AccountId].AvatarSources)),
            ],
            rowsPage.NextCursor);
    }

    // Member-initialised, not positional: EF projects it in SQL.
    private sealed class Row
    {
        public Guid AccountId { get; init; }

        public DateTimeOffset VotedAt { get; init; }
    }

    // The account of a signed-in request: the sub claim of the access token (FR-ID-2).
    private static Guid? AccountOf(ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true
        && Guid.TryParse((user.FindFirst("sub") ?? user.FindFirst(ClaimTypes.NameIdentifier))?.Value, out var id)
            ? id
            : null;
}
