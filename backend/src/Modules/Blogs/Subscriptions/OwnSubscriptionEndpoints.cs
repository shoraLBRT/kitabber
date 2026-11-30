using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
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
/// blogs and topics, the newest subscriptions first, searched by name and nickname and narrowed to blogs or topics — and
/// <c>…/unsubscribe</c>, which drops several of them in one action. Only one's own subscriptions: the account comes from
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
