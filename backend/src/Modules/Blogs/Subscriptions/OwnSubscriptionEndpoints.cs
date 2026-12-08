using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Platform.Http;
using Platform.Http.Pagination;
using Platform.Http.Problems;
using Platform.Modules.Blogs.Topics;
using Platform.Modules.Media.Contracts;

namespace Platform.Modules.Blogs.Subscriptions;

/// <summary>The blogs and topics to unsubscribe from at once (E11-05, ADR-0130).</summary>
/// <param name="BlogIds">1 to <see cref="OwnSubscriptionRules.MaxBulk"/> blog or topic identifiers.</param>
public sealed record BulkUnsubscribeInput(IReadOnlyList<Guid>? BlogIds);

/// <summary>The outcome of a bulk unsubscribe.</summary>
/// <param name="Unsubscribed">How many of the given blogs the account followed and follows no more.</param>
public sealed record BulkUnsubscribeResult(int Unsubscribed);

/// <summary>The button «Подписаться» of one blog or topic for the signed-in account (E11-03a, ADR-0227).</summary>
/// <param name="Id">The blog or topic.</param>
/// <param name="Subscribed">The account follows it.</param>
/// <param name="CanSubscribe">A new subscription would be taken: not one's own blog, not a topic hidden by the administration.</param>
public sealed record SubscriptionMark(Guid Id, bool Subscribed, bool CanSubscribe);

/// <summary>The marks of the asked blogs and topics.</summary>
/// <param name="Blogs">One mark per blog or topic; one that does not exist is left out.</param>
public sealed record SubscriptionMarksView(IReadOnlyList<SubscriptionMark> Blogs);

/// <summary>Which subscriptions of the section «Подписки» to show.</summary>
public enum OwnSubscriptionKind
{
    /// <summary>Blogs and topics.</summary>
    All = 0,

    /// <summary>Personal blogs only.</summary>
    Personal = 1,

    /// <summary>Topics only.</summary>
    Topic = 2,
}

/// <summary>The rules of the section «Подписки» (E11-05, FR-SUB, ADR-0130), apart from the database.</summary>
public static class OwnSubscriptionRules
{
    /// <summary>One bulk unsubscribe takes at most this many blogs: five pages of the list.</summary>
    public const int MaxBulk = 100;

    /// <summary>One request for the marks of a page's blogs names at most this many (ADR-0227).</summary>
    public const int MaxMarks = 100;

    /// <summary>The kind of the query's <c>type</c>: none or <c>all</c>, <c>personal</c>, <c>topic</c>; <c>null</c> otherwise.</summary>
    public static OwnSubscriptionKind? ParseKind(string? type) => type switch
    {
        null or "" or "all" => OwnSubscriptionKind.All,
        "personal" => OwnSubscriptionKind.Personal,
        "topic" => OwnSubscriptionKind.Topic,
        _ => null,
    };

    /// <summary>Why the blogs of a bulk unsubscribe are refused, or <c>null</c> when they are fine.</summary>
    public static string? BulkProblem(IReadOnlyCollection<Guid>? blogIds) => blogIds switch
    {
        null or { Count: 0 } => "Выберите хотя бы одну подписку.",
        { Count: > MaxBulk } => $"Не больше {MaxBulk} подписок за раз.",
        _ when blogIds.Contains(Guid.Empty) => "Такого блога нет.",
        _ => null,
    };
}

/// <summary>
/// <c>/api/v1/subscriptions</c> (E11-05, FR-SUB, ADR-0130): the section «Подписки» of the signed-in account — its own
/// blogs and topics, the newest subscriptions first, searched by name and nickname and narrowed to blogs or topics —;
/// <c>…/unsubscribe</c>, which drops several of them in one action, and <c>…/marks</c> (E11-03a, ADR-0227), the state of
/// «Подписаться» for the blogs and topics of a feed's cards. Only one's own subscriptions: the account comes from
/// the token, never from the request.
/// </summary>
public sealed class OwnSubscriptionEndpoints : IApiEndpoints
{
    public void MapV1(IEndpointRouteBuilder v1)
    {
        var own = v1.MapGroup("/subscriptions").WithTags("Subscriptions").RequireAuthorization();
        own.MapGet("", ListAsync)
            .Produces<CursorPage<SubscriptionCard>>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("GetOwnSubscriptions")
            .WithSummary("The blogs and topics the signed-in account follows, the newest first, searched by name");
        own.MapGet("/marks", MarksAsync)
            .Produces<SubscriptionMarksView>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("GetSubscriptionMarks")
            .WithSummary("Which of the given blogs and topics the account follows or may follow, for the cards of a feed");
        own.MapPost("/unsubscribe", UnsubscribeAsync)
            .AllowedWhileRestricted("Unsubscribing removes one's own subscriptions.")
            .Produces<BulkUnsubscribeResult>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("UnsubscribeFromMany")
            .WithSummary("Unsubscribes the signed-in account from several blogs and topics at once; idempotent");
    }

    private static async Task<IResult> ListAsync(
        string? q,
        string? type,
        [AsParameters] PageQuery query,
        ClaimsPrincipal user,
        BlogsDbContext db,
        IMediaLibrary media,
        CancellationToken ct)
    {
        if (AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        var search = TopicCatalogRules.NormalizeQuery(q);
        var kind = OwnSubscriptionRules.ParseKind(type);
        var errors = new Dictionary<string, string[]>();
        if (!TopicCatalogRules.IsValidQuery(search))
        {
            errors["q"] = [$"Поиск — не длиннее {TopicCatalogRules.QueryMaxLength} символов."];
        }

        if (kind is null)
        {
            errors["type"] = ["Тип — all, personal или topic."];
        }

        if (errors.Count > 0)
        {
            return ApiProblems.Validation(errors);
        }

        var page = query.ToRequest<SubscriptionListCursor>();
        var rows = db.Subscriptions.AsNoTracking()
            .Where(s => s.AccountId == account)
            .Join(
                db.Subsites,
                s => s.SubsiteId,
                b => b.Id,
                (s, b) => new SubscriptionListEndpoints.Row { SubscribedAt = s.CreatedAt, Key = s.SubsiteId, Blog = b });
        if (kind is not OwnSubscriptionKind.All)
        {
            var subsiteType = kind is OwnSubscriptionKind.Topic ? SubsiteType.Topic : SubsiteType.Personal;
            rows = rows.Where(r => r.Blog.Type == subsiteType);
        }

        // One's own subscriptions are few: a filter over them is enough, no search engine (ADR-0130).
        if (search is not null)
        {
            var pattern = TopicCatalogRules.ContainsPattern(search);
            rows = rows.Where(r =>
                EF.Functions.ILike(r.Blog.Name!, pattern, @"\") || EF.Functions.ILike(r.Blog.Nickname!, pattern, @"\"));
        }

        var result = await SubscriptionListEndpoints.PageAsync(rows, page, account, db, media, ct);
        return TypedResults.Ok(result);
    }

    // One request for all the cards of a feed (ADR-0227): the public feeds carry nothing of the reader and stay cacheable.
    private static async Task<IResult> MarksAsync(
        [FromQuery(Name = "ids")] string[]? ids, ClaimsPrincipal user, BlogsDbContext db, CancellationToken ct)
    {
        if (AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        var asked = new HashSet<Guid>();
        foreach (var id in ids ?? [])
        {
            if (!Guid.TryParse(id, out var blogId))
            {
                return ApiProblems.Validation(
                    new Dictionary<string, string[]> { ["ids"] = ["Это не идентификатор блога."] });
            }

            asked.Add(blogId);
        }

        if (asked.Count > OwnSubscriptionRules.MaxMarks)
        {
            return ApiProblems.Validation(
                new Dictionary<string, string[]> { ["ids"] = [$"Не больше {OwnSubscriptionRules.MaxMarks} блогов за запрос."] });
        }

        if (asked.Count == 0)
        {
            return TypedResults.Ok(new SubscriptionMarksView([]));
        }

        var rows = await db.Subsites.AsNoTracking()
            .Where(b => asked.Contains(b.Id))
            .OrderBy(b => b.Id)
            .Select(b => new
            {
                b.Id,
                b.Type,
                b.OwnerAccountId,
                b.HiddenByAdmin,
                Subscribed = db.Subscriptions.Any(s => s.AccountId == account && s.SubsiteId == b.Id),
            })
            .ToListAsync(ct);
        return TypedResults.Ok(new SubscriptionMarksView(
        [
            .. rows.Select(b => new SubscriptionMark(
                b.Id,
                b.Subscribed,
                !b.HiddenByAdmin && SubscriptionRules.Refusal(account, b.Type, b.OwnerAccountId) is null)),
        ]));
    }

    // Deletes only the caller's own rows: someone else's subscription, a blog the account does not follow and an
    // unknown blog are skipped, so repeating the request changes nothing (ADR-0130). Unsubscribing is not announced.
    private static async Task<IResult> UnsubscribeAsync(
        BulkUnsubscribeInput input, ClaimsPrincipal user, BlogsDbContext db, CancellationToken ct)
    {
        if (AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        if (OwnSubscriptionRules.BulkProblem(input.BlogIds) is { } problem)
        {
            return ApiProblems.Validation(new Dictionary<string, string[]> { ["blogIds"] = [problem] });
        }

        var ids = input.BlogIds!.Distinct().ToList();
        var removed = await db.Subscriptions
            .Where(s => s.AccountId == account && ids.Contains(s.SubsiteId))
            .ExecuteDeleteAsync(ct);
        return TypedResults.Ok(new BulkUnsubscribeResult(removed));
    }

    // The account of a signed-in request: the sub claim of the access token (FR-ID-2).
    private static Guid? AccountOf(ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true
        && Guid.TryParse((user.FindFirst("sub") ?? user.FindFirst(ClaimTypes.NameIdentifier))?.Value, out var id)
            ? id
            : null;
}
