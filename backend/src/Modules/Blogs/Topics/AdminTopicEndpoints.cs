using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Platform.Http;
using Platform.Http.Pagination;
using Platform.Http.Problems;
using Platform.Messaging;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Blogs.Profiles;
using Platform.Modules.Blogs.Subscriptions;
using Platform.Modules.Identity.Contracts;

namespace Platform.Modules.Blogs.Topics;

/// <summary>A topic as the admin panel's «Темы» shows it (E15-12, ADR-0176).</summary>
/// <param name="Id">The topic.</param>
/// <param name="Name">Its name.</param>
/// <param name="Nickname">Its address without the slash; <c>null</c> for a merged topic.</param>
/// <param name="Description">What it is about.</param>
/// <param name="Owner">The owner; <c>null</c> for a topic without one.</param>
/// <param name="Hidden">The administration hid it: it is out of the catalogue, the search and the feeds.</param>
/// <param name="MergedIntoId">The topic it was merged into; <c>null</c> while it is not merged.</param>
/// <param name="SubscriberCount">How many accounts follow it.</param>
/// <param name="CreatedAt">When it was made.</param>
public sealed record AdminTopicView(
    Guid Id,
    string? Name,
    string? Nickname,
    string? Description,
    TopicMember? Owner,
    bool Hidden,
    Guid? MergedIntoId,
    int SubscriberCount,
    DateTimeOffset CreatedAt);

/// <summary>Hides or shows a topic (ADR-0176).</summary>
/// <param name="Hidden"><c>true</c> hides it, <c>false</c> shows it again.</param>
public sealed record TopicVisibilityInput(bool Hidden);

/// <summary>The administration's rename of a topic (ADR-0176): both fields are required.</summary>
/// <param name="Name">The new name: the rules of a new topic.</param>
/// <param name="Nickname">The new address; the old one leads to the new one.</param>
public sealed record TopicRenameInput(string? Name, string? Nickname);

/// <summary>The topic that takes a merged one (ADR-0176).</summary>
/// <param name="IntoTopicId">The topic that takes the posts and the subscribers.</param>
public sealed record TopicMergeInput(Guid? IntoTopicId);

/// <summary>The cursor of the admin list of topics: the newest first (ADR-0006).</summary>
/// <param name="Id">The last topic of the page.</param>
public sealed record AdminTopicCursor(Guid Id);

/// <summary>
/// <c>/api/v1/admin/topics</c> (E15-12, FR-MOD, ADR-0176): the administration's management of topics under
/// <c>topics.manage</c>. An administrator finds a topic, hides and shows it, renames it, merges it into another and gives
/// it to another owner without the consent of ADR-0121. Every action goes into the moderators' journal through
/// <see cref="TopicAdministered"/>.
/// </summary>
public sealed class AdminTopicEndpoints : IApiEndpoints
{
    /// <summary>The problem code of an action on a topic that was merged into another.</summary>
    public const string TopicMergedCode = "blogs.topic_merged";

    /// <summary>The most characters of the search.</summary>
    public const int QueryMaxLength = 64;

    private const string _exemption = "Managing topics is an admin's act, not the account's own content.";

    public void MapV1(IEndpointRouteBuilder v1)
    {
        var topics = v1.MapGroup("/admin/topics").WithTags("Admin")
            .RequireAuthorization(Permissions.Policy(Permissions.TopicsManage));
        topics.MapGet(string.Empty, ListAsync)
            .Produces<CursorPage<AdminTopicView>>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithName("ListAdminTopics")
            .WithSummary("Lists the topics, hidden ones too, newest first, by a part of the name or the address");
        topics.MapGet("/{id:guid}", GetAsync)
            .Produces<AdminTopicView>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetAdminTopic")
            .WithSummary("Gives a topic as the admin panel shows it, a merged one too");
        topics.MapPut("/{id:guid}/visibility", SetVisibilityAsync)
            .AllowedWhileRestricted(_exemption)
            .Produces<AdminTopicView>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("SetAdminTopicVisibility")
            .WithSummary("Hides a topic from the catalogue, the search and the feeds, or shows it again");
        topics.MapPut("/{id:guid}/name", RenameAsync)
            .AllowedWhileRestricted(_exemption)
            .Produces<AdminTopicView>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("RenameAdminTopic")
            .WithSummary("Renames a topic and changes its address; the old address leads to the new one");
        topics.MapPost("/{id:guid}/merge", MergeAsync)
            .AllowedWhileRestricted(_exemption)
            .Produces<AdminTopicView>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("MergeAdminTopic")
            .WithSummary("Merges a topic into another for good: its posts, subscribers and address go there");
        topics.MapPut("/{id:guid}/owner", ChangeOwnerAsync)
            .AllowedWhileRestricted(_exemption)
            .Produces<AdminTopicView>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("ChangeAdminTopicOwner")
            .WithSummary("Gives a topic to the account of a personal blog's nickname, without its consent");
    }

    private static async Task<IResult> ListAsync(
        [FromQuery(Name = "q")] string? q,
        [AsParameters] PageQuery query,
        BlogsDbContext db,
        CancellationToken ct)
    {
        var search = SubsiteRules.Clean(q?.TrimStart('/', '@'));
        if (search?.Length > QueryMaxLength)
        {
            return ApiProblems.Validation(new Dictionary<string, string[]>
            {
                ["q"] = [$"Поиск — не длиннее {QueryMaxLength} символов."],
            });
        }

        var page = query.ToRequest<AdminTopicCursor>();
        var rows = db.Subsites.AsNoTracking().Where(s => s.Type == SubsiteType.Topic && s.MergedIntoId == null);
        if (search is not null)
        {
            var pattern = TopicCatalogRules.ContainsPattern(search);
            rows = rows.Where(s => (s.Name != null && EF.Functions.ILike(s.Name, pattern, @"\"))
                || (s.Nickname != null && EF.Functions.ILike(s.Nickname, pattern, @"\")));
        }

        if (page.After is { } after)
        {
            rows = rows.Where(s => s.Id.CompareTo(after.Id) < 0);
        }

        var fetched = await rows.OrderByDescending(s => s.Id).Take(page.FetchCount).ToListAsync(ct);
        var views = await ViewsAsync(db, fetched, ct);
        return TypedResults.Ok(page.ToPage(views, view => new AdminTopicCursor(view.Id)));
    }

    private static async Task<IResult> GetAsync(Guid id, BlogsDbContext db, CancellationToken ct) =>
        await db.Subsites.AsNoTracking().SingleOrDefaultAsync(s => s.Id == id && s.Type == SubsiteType.Topic, ct)
            is { } topic
            ? TypedResults.Ok(await ViewAsync(db, topic, ct))
            : ApiProblems.NotFound(TopicManagementEndpoints.TopicNotFoundCode);

    private static async Task<IResult> SetVisibilityAsync(
        Guid id,
        TopicVisibilityInput input,
        ClaimsPrincipal user,
        BlogsDbContext db,
        IModuleOutbox<BlogsDbContext> outbox,
        GuestPrivacyCache guestPrivacy,
        TimeProvider time,
        CancellationToken ct)
    {
        if (await TopicAsync(db, id, ct) is not { } topic)
        {
            return ApiProblems.NotFound(TopicManagementEndpoints.TopicNotFoundCode);
        }

        if (topic.MergedIntoId is not null)
        {
            return MergedProblem();
        }

        if (topic.HiddenByAdmin != input.Hidden)
        {
            var now = time.GetUtcNow();
            topic.SetHiddenByAdmin(input.Hidden);
            await outbox.Publish(
                Administered(topic, input.Hidden ? TopicAdminActions.Hide : TopicAdminActions.Show, user, now), ct);
            // Search drops a hidden topic and finds a shown one again (ADR-0094).
            await outbox.Publish(new BlogChanged(topic.Id, now), ct);
            await db.SaveChangesAsync(ct);
            // The feeds read the hidden topics from the shared cache.
            await guestPrivacy.DropAsync(ct);
        }

        return TypedResults.Ok(await ViewAsync(db, topic, ct));
    }

    private static async Task<IResult> RenameAsync(
        Guid id,
        TopicRenameInput input,
        ClaimsPrincipal user,
        BlogsDbContext db,
        IModuleOutbox<BlogsDbContext> outbox,
        TopicStopList stopList,
        TimeProvider time,
        CancellationToken ct)
    {
        if (await TopicAsync(db, id, ct) is not { } topic)
        {
            return ApiProblems.NotFound(TopicManagementEndpoints.TopicNotFoundCode);
        }

        if (topic.MergedIntoId is not null)
        {
            return MergedProblem();
        }

        var name = SubsiteRules.Clean(input.Name);
        var nickname = SubsiteRules.NormalizeNickname(input.Nickname);
        var words = await stopList.WordsAsync(ct);
        var errors = new Dictionary<string, string[]>();
        if (TopicEndpoints.NameProblem(name, words) is { } nameProblem)
        {
            errors["name"] = [nameProblem];
        }

        if (TopicEndpoints.NicknameProblem(input.Nickname, nickname, words) is { } nicknameProblem)
        {
            errors["nickname"] = [nicknameProblem];
        }

        if (!errors.ContainsKey("name") && await TopicEndpoints.NameTakenAsync(db, name!, ct, topic.Id))
        {
            errors["name"] = ["Тема с таким названием уже есть."];
        }

        var now = time.GetUtcNow();
        if (!errors.ContainsKey("nickname") && await BlogAddresses.IsTakenAsync(db, nickname!, topic.Id, now, ct))
        {
            errors["nickname"] = [TopicEndpoints.AddressTaken];
        }

        if (errors.Count > 0)
        {
            return ApiProblems.Validation(errors);
        }

        var formerName = topic.Name;
        var formerNickname = topic.Nickname;
        if (formerName == name && formerNickname == nickname)
        {
            return TypedResults.Ok(await ViewAsync(db, topic, ct));
        }

        if (formerNickname != nickname)
        {
            // The topic's own old address, taken back, stops being an old address.
            await BlogAddresses.ClaimAsync(db, nickname!, ct);
        }

        if (topic.RenameByAdmin(name!, nickname!) is { } released)
        {
            // The old address leads to the new one (ADR-0090).
            BlogAddresses.Release(db, released, topic.Id, now);
        }

        await outbox.Publish(
            Administered(topic, TopicAdminActions.Rename, user, now, $"«{formerName}» /{formerNickname} → «{name}» /{nickname}"),
            ct);
        await outbox.Publish(new BlogChanged(topic.Id, now), ct);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (BlogAddresses.IsAddressRace(e))
        {
            return ApiProblems.Validation(new Dictionary<string, string[]> { ["nickname"] = [TopicEndpoints.AddressTaken] });
        }

        return TypedResults.Ok(await ViewAsync(db, topic, ct));
    }

    // Irreversible (ADR-0176): the subscribers move without duplicates, the moderators and an offer of the merged topic
    // are dropped, its addresses lead to the other topic; the Posts module moves the posts on the event.
    private static async Task<IResult> MergeAsync(
        Guid id,
        TopicMergeInput input,
        ClaimsPrincipal user,
        BlogsDbContext db,
        IModuleOutbox<BlogsDbContext> outbox,
        GuestPrivacyCache guestPrivacy,
        TimeProvider time,
        CancellationToken ct)
    {
        if (await TopicAsync(db, id, ct) is not { } topic)
        {
            return ApiProblems.NotFound(TopicManagementEndpoints.TopicNotFoundCode);
        }

        if (topic.MergedIntoId is not null)
        {
            return MergedProblem();
        }

        if (input.IntoTopicId is not { } intoId || intoId == topic.Id
            || await TopicAsync(db, intoId, ct) is not { MergedIntoId: null } into)
        {
            return ApiProblems.Validation(new Dictionary<string, string[]>
            {
                ["intoTopicId"] = ["Укажите другую тему, которая не объединена с третьей."],
            });
        }

        var now = time.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var subscriptions = await db.Subscriptions.Where(s => s.SubsiteId == topic.Id).ToListAsync(ct);
        var already = (await db.Subscriptions.AsNoTracking()
                .Where(s => s.SubsiteId == into.Id)
                .Select(s => s.AccountId)
                .ToListAsync(ct))
            .ToHashSet();
        foreach (var subscription in subscriptions)
        {
            db.Subscriptions.Remove(subscription);
            if (already.Add(subscription.AccountId))
            {
                var moved = Subscription.Create(subscription.AccountId, into.Id, subscription.CreatedAt);
                moved.SetNewPostNotifications(subscription.NotifyNewPosts);
                db.Subscriptions.Add(moved);
            }
        }

        db.TopicModerators.RemoveRange(await db.TopicModerators.Where(m => m.SubsiteId == topic.Id).ToListAsync(ct));
        db.TopicTransferOffers.RemoveRange(
            await db.TopicTransferOffers.Where(o => o.SubsiteId == topic.Id).ToListAsync(ct));
        await db.FormerNicknames.Where(f => f.SubsiteId == topic.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(f => f.SubsiteId, into.Id), ct);
        var formerName = topic.Name;
        if (topic.MergeInto(into.Id) is { } released)
        {
            BlogAddresses.Release(db, released, into.Id, now);
        }

        await outbox.Publish(
            Administered(topic, TopicAdminActions.Merge, user, now, $"«{formerName}» → «{into.Name}»") with
            {
                IntoTopicId = into.Id,
            },
            ct);
        await outbox.Publish(new BlogChanged(topic.Id, now), ct);
        await outbox.Publish(new BlogChanged(into.Id, now), ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await guestPrivacy.DropAsync(ct);
        return TypedResults.Ok(await ViewAsync(db, into, ct));
    }

    // The administration's override of ADR-0121: no consent and no limit of topics per account; an offer the owner made
    // is dropped, and the new owner is not their own moderator.
    private static async Task<IResult> ChangeOwnerAsync(
        Guid id,
        TopicMemberInput input,
        ClaimsPrincipal user,
        BlogsDbContext db,
        IModuleOutbox<BlogsDbContext> outbox,
        TimeProvider time,
        CancellationToken ct)
    {
        if (await TopicAsync(db, id, ct) is not { } topic)
        {
            return ApiProblems.NotFound(TopicManagementEndpoints.TopicNotFoundCode);
        }

        if (topic.MergedIntoId is not null)
        {
            return MergedProblem();
        }

        if (await TopicManagementEndpoints.MemberByNicknameAsync(db, input.Nickname, ct) is not { } account)
        {
            return ApiProblems.Validation(new Dictionary<string, string[]>
            {
                ["nickname"] = ["Нет блога с таким никнеймом."],
            });
        }

        var former = topic.OwnerAccountId;
        if (former == account)
        {
            return TypedResults.Ok(await ViewAsync(db, topic, ct));
        }

        var now = time.GetUtcNow();
        topic.TransferTo(account);
        db.TopicTransferOffers.RemoveRange(
            await db.TopicTransferOffers.Where(o => o.SubsiteId == topic.Id).ToListAsync(ct));
        db.TopicModerators.RemoveRange(
            await db.TopicModerators.Where(m => m.SubsiteId == topic.Id && m.AccountId == account).ToListAsync(ct));
        await outbox.Publish(
            Administered(topic, TopicAdminActions.ChangeOwner, user, now, former is { } f ? $"{f} → {account}" : null) with
            {
                FormerOwnerAccountId = former,
            },
            ct);
        await outbox.Publish(new BlogChanged(topic.Id, now), ct);
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(await ViewAsync(db, topic, ct));
    }

    private static Task<Subsite?> TopicAsync(BlogsDbContext db, Guid id, CancellationToken ct) =>
        db.Subsites.SingleOrDefaultAsync(s => s.Id == id && s.Type == SubsiteType.Topic, ct);

    private static IResult MergedProblem() =>
        ApiProblems.Conflict(TopicMergedCode, "Тема объединена с другой: с ней больше ничего не сделать.");

    private static TopicAdministered Administered(
        Subsite topic, string action, ClaimsPrincipal user, DateTimeOffset now, string? note = null) =>
        new(topic.Id, action, ProfileEndpoints.AccountOf(user) ?? Guid.Empty, topic.OwnerAccountId, null, null, note, now);

    private static async Task<AdminTopicView> ViewAsync(BlogsDbContext db, Subsite topic, CancellationToken ct) =>
        (await ViewsAsync(db, [topic], ct))[0];

    private static async Task<IReadOnlyList<AdminTopicView>> ViewsAsync(
        BlogsDbContext db, IReadOnlyList<Subsite> topics, CancellationToken ct)
    {
        var ids = topics.Select(t => t.Id).ToList();
        var counts = await db.Subscriptions.AsNoTracking()
            .Where(s => ids.Contains(s.SubsiteId))
            .GroupBy(s => s.SubsiteId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var owners = topics.Where(t => t.OwnerAccountId is not null).Select(t => t.OwnerAccountId!.Value).Distinct().ToList();
        var blogs = await db.Subsites.AsNoTracking()
            .Where(s => s.Type == SubsiteType.Personal && s.OwnerAccountId != null && owners.Contains(s.OwnerAccountId.Value))
            .ToDictionaryAsync(s => s.OwnerAccountId!.Value, ct);
        return
        [
            .. topics.Select(t => new AdminTopicView(
                t.Id,
                t.Name,
                t.Nickname,
                t.Description,
                t.OwnerAccountId is { } owner
                    ? blogs.TryGetValue(owner, out var blog)
                        ? new TopicMember(owner, blog.Id, blog.Name, blog.Nickname)
                        : new TopicMember(owner, null, null, null)
                    : null,
                t.HiddenByAdmin,
                t.MergedIntoId,
                counts.GetValueOrDefault(t.Id),
                t.CreatedAt)),
        ];
    }
}
