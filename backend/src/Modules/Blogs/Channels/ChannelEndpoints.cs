using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Platform.Http;
using Platform.Http.Problems;
using Platform.Messaging;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Blogs.Profiles;

namespace Platform.Modules.Blogs.Channels;

/// <summary>A channel linked to the blog.</summary>
/// <param name="Channel">The channel's identifier in Telegram.</param>
/// <param name="Url">The public link to the channel; <c>null</c> for a private one.</param>
/// <param name="Relay">What becomes of the channel's new posts: <c>confirm</c>, <c>auto</c> or <c>off</c> (FR-TG-4).</param>
/// <param name="OriginalLink">Whether the channel's posts on the platform show the link to their original (FR-TG-5).</param>
/// <param name="GuestComments">
/// Whether the comments of the channel's discussion group are carried over under its posts (FR-TG-6); off until the
/// author turns them on.
/// </param>
/// <param name="TopicId">The topic the channel's new posts go to; <c>null</c> — the blog itself (FR-TG-7).</param>
/// <param name="Filter">Which new posts of the channel are carried over (FR-TG-7).</param>
/// <param name="Announcements">
/// Whether the author may announce the posts of the platform in the channel (FR-TG-8); off until they turn it on.
/// </param>
public sealed record LinkedChannelView(
    string Channel,
    string? Url,
    DateTimeOffset LinkedAt,
    string Relay,
    bool OriginalLink,
    bool GuestComments,
    Guid? TopicId,
    ChannelFilterView Filter,
    bool Announcements);

/// <summary>Which new posts of a channel are carried over (FR-TG-7, ADR-0249); a fresh channel carries every post.</summary>
/// <param name="Hashtag">Only the posts with this hashtag, without <c>#</c>; <c>null</c> — any post.</param>
/// <param name="Kinds">The kinds carried: <c>text</c>, <c>photo</c>, <c>video</c>, <c>poll</c>, <c>file</c>.</param>
/// <param name="MinLength">The shortest text of a carried post, in characters; 0 — any.</param>
public sealed record ChannelFilterView(string? Hashtag, IReadOnlyList<string> Kinds, int MinLength);

/// <summary>The author's filter of the channel's new posts (FR-TG-7, ADR-0249).</summary>
/// <param name="Hashtag">Only the posts with this hashtag; empty or <c>null</c> — any post.</param>
/// <param name="Kinds">At least one of <c>text</c>, <c>photo</c>, <c>video</c>, <c>poll</c>, <c>file</c>.</param>
/// <param name="MinLength">The shortest text, from 0 to 4096 characters.</param>
public sealed record ChannelFilterInput(string? Hashtag, IReadOnlyList<string>? Kinds, int? MinLength);

/// <summary>Where the channel's new posts go (FR-TG-7, ADR-0249).</summary>
/// <param name="TopicId">A topic open for posts; <c>null</c> — the author's blog.</param>
public sealed record ChannelTopicInput(Guid? TopicId);

/// <summary>The author's choice to carry the comments of the channel's discussion group over (FR-TG-6).</summary>
/// <param name="Taken"><c>true</c> — new comments of the group appear under the posts as guest ones, <c>false</c> — they do not.</param>
public sealed record ChannelGuestCommentsInput(bool? Taken);

/// <summary>The author's choice to announce the posts of the platform in the channel (FR-TG-8, ADR-0257).</summary>
/// <param name="Announced"><c>true</c> — a post may be announced in the channel, <c>false</c> — it may not.</param>
public sealed record ChannelAnnouncementsInput(bool? Announced);

/// <summary>The author's choice to show or hide the link to the original on the channel's posts (FR-TG-5).</summary>
/// <param name="Shown"><c>true</c> — the posts lead to their original in the channel, <c>false</c> — they do not.</param>
public sealed record ChannelOriginalLinkInput(bool? Shown);

/// <summary>The author's choice of what becomes of the channel's new posts.</summary>
/// <param name="Relay"><c>confirm</c> — offer each post, <c>auto</c> — publish it, <c>off</c> — do nothing.</param>
public sealed record ChannelRelayInput(string? Relay);

/// <summary>The channel the code was published in, waiting for the author's confirmation.</summary>
public sealed record SeenChannelView(string Channel, string? Title, string? Url, DateTimeOffset SeenAt);

/// <summary>The open request: the code to publish in the channel and, once it is seen there, the channel.</summary>
public sealed record ChannelLinkRequestView(string Code, DateTimeOffset ExpiresAt, SeenChannelView? Seen);

/// <summary>The channels of the blog and the open request, if any.</summary>
public sealed record OwnChannelsView(IReadOnlyList<LinkedChannelView> Channels, ChannelLinkRequestView? Request);

/// <summary>
/// <c>/api/v1/profiles/me/channels</c> (E19-03, FR-TG-1, ADR-0238): the Telegram channels of the signed-in account's
/// personal blog. The author asks for a one-time code, publishes it in the channel where the platform's bot is an
/// administrator, and confirms the channel the code was seen in; a linked channel is unlinked here too. The blog comes
/// from the token, never from the request.
/// </summary>
public sealed class ChannelEndpoints : IApiEndpoints
{
    public const string NotSeen = "channel_code_not_seen";
    public const string Expired = "channel_code_expired";
    public const string Taken = "channel_taken";

    public void MapV1(IEndpointRouteBuilder v1)
    {
        var channels = v1.MapGroup("/profiles/me/channels").WithTags("Profiles").RequireAuthorization();
        channels.MapGet("", ListAsync)
            .Produces<OwnChannelsView>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("GetOwnChannels")
            .WithSummary("The Telegram channels of the signed-in account's blog and the open link request");
        channels.MapPost("/request", RequestAsync)
            .RequiresUnrestrictedAccount()
            .Produces<ChannelLinkRequestView>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("RequestChannelLink")
            .WithSummary("A fresh one-time code to publish in the channel; replaces the open request of the blog");
        channels.MapPost("/confirm", ConfirmAsync)
            .RequiresUnrestrictedAccount()
            .Produces<LinkedChannelView>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("ConfirmChannelLink")
            .WithSummary("Links the channel the code was seen in to the signed-in account's blog");
        channels.MapDelete("/request", CancelAsync)
            .AllowedWhileRestricted("Dropping one's own link request changes nothing others see.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("CancelChannelLink")
            .WithSummary("Drops the open link request of the signed-in account's blog; idempotent");
        channels.MapDelete("/{channel}", UnlinkAsync)
            .AllowedWhileRestricted("Unlinking stops carrying one's own channel over.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesValidationProblem()
            .WithName("UnlinkChannel")
            .WithSummary(
                "Unlinks a channel of the signed-in account's blog: its posts are no longer carried over, its guest comments "
                + "are erased, and with posts=hide the carried-over posts become drafts");
        channels.MapPut("/{channel}/relay", ChangeRelayAsync)
            .RequiresUnrestrictedAccount()
            .Produces<LinkedChannelView>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("ChangeChannelRelay")
            .WithSummary("Chooses what becomes of the new posts of a channel of the signed-in account's blog");
        channels.MapPut("/{channel}/original-link", ChangeOriginalLinkAsync)
            .RequiresUnrestrictedAccount()
            .Produces<LinkedChannelView>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("ChangeChannelOriginalLink")
            .WithSummary("Shows or hides the link to the original on the posts of a channel of the signed-in account's blog");
        channels.MapPut("/{channel}/guest-comments", ChangeGuestCommentsAsync)
            .RequiresUnrestrictedAccount()
            .Produces<LinkedChannelView>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("ChangeChannelGuestComments")
            .WithSummary("Turns on or off the guest comments from the discussion group of a channel of the signed-in account's blog");
        channels.MapPut("/{channel}/announcements", ChangeAnnouncementsAsync)
            .RequiresUnrestrictedAccount()
            .Produces<LinkedChannelView>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("ChangeChannelAnnouncements")
            .WithSummary("Turns on or off the announcements of the platform's posts in a channel of the signed-in account's blog");
        channels.MapPut("/{channel}/filter", ChangeFilterAsync)
            .RequiresUnrestrictedAccount()
            .Produces<LinkedChannelView>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("ChangeChannelFilter")
            .WithSummary("Chooses which new posts of a channel of the signed-in account's blog are carried over");
        channels.MapPut("/{channel}/topic", ChangeTopicAsync)
            .RequiresUnrestrictedAccount()
            .Produces<LinkedChannelView>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("ChangeChannelTopic")
            .WithSummary("Sends the new posts of a channel of the signed-in account's blog to a topic or back to the blog");
    }

    private static async Task<IResult> ListAsync(
        ClaimsPrincipal user, PersonalBlogs blogs, BlogsDbContext db, TimeProvider time, CancellationToken ct)
    {
        if (ProfileEndpoints.AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        var blog = await blogs.EnsureAsync(account, ct);
        var linked = await db.Channels.AsNoTracking()
            .Where(c => c.SubsiteId == blog.Id)
            .OrderBy(c => c.LinkedAt)
            .ToListAsync(ct);
        var request = await db.ChannelLinkRequests.AsNoTracking().SingleOrDefaultAsync(r => r.SubsiteId == blog.Id, ct);
        return TypedResults.Ok(new OwnChannelsView(
            linked.Select(View).ToList(), request is null || request.IsExpired(time.GetUtcNow()) ? null : View(request)));
    }

    private static async Task<IResult> RequestAsync(
        ClaimsPrincipal user, PersonalBlogs blogs, ChannelLinks links, CancellationToken ct)
    {
        if (ProfileEndpoints.AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        var blog = await blogs.EnsureAsync(account, ct);
        return TypedResults.Ok(View(await links.RequestAsync(blog.Id, account, ct)));
    }

    private static async Task<IResult> ConfirmAsync(
        ClaimsPrincipal user, PersonalBlogs blogs, ChannelLinks links, CancellationToken ct)
    {
        if (ProfileEndpoints.AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        var blog = await blogs.EnsureAsync(account, ct);
        var (outcome, channel) = await links.ConfirmAsync(blog.Id, ct);
        return outcome switch
        {
            ChannelLinkOutcome.Linked => TypedResults.Ok(View(channel!)),
            ChannelLinkOutcome.Expired => ApiProblems.Conflict(Expired, "Код устарел. Получите новый."),
            ChannelLinkOutcome.Taken => ApiProblems.Conflict(Taken, "Этот канал уже привязан к другому блогу."),
            _ => ApiProblems.Conflict(NotSeen, "Код ещё не появился в канале, где бот — администратор."),
        };
    }

    private static async Task<IResult> CancelAsync(
        ClaimsPrincipal user, PersonalBlogs blogs, BlogsDbContext db, CancellationToken ct)
    {
        if (ProfileEndpoints.AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        if (await blogs.FindAsync(account, ct) is { } blog)
        {
            await db.ChannelLinkRequests.Where(r => r.SubsiteId == blog.Id).ExecuteDeleteAsync(ct);
        }

        return TypedResults.NoContent();
    }

    private static async Task<IResult> UnlinkAsync(
        string channel,
        string? posts,
        ClaimsPrincipal user,
        PersonalBlogs blogs,
        ChannelLinks links,
        IModuleOutbox<BlogsDbContext> outbox,
        CancellationToken ct)
    {
        if (ProfileEndpoints.AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        // What becomes of the carried-over posts is the author's choice (FR-TG-1): kept as they are by default.
        if (posts is not (null or KeepPosts or HidePosts))
        {
            return ApiProblems.Validation(new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["posts"] = [$"Выберите «{KeepPosts}» или «{HidePosts}»."],
            });
        }

        return await blogs.FindAsync(account, ct) is { } blog
            && await links.UnlinkAsync(blog.Id, account, channel, posts == HidePosts, outbox, ct)
            ? TypedResults.NoContent()
            : ApiProblems.NotFound(detail: "У вашего блога нет такого канала.");
    }

    /// <summary>Unlinking keeps the posts carried over from the channel (<c>?posts=keep</c>, the default).</summary>
    internal const string KeepPosts = "keep";

    /// <summary>Unlinking takes the posts carried over from the channel off to the author's drafts (<c>?posts=hide</c>).</summary>
    internal const string HidePosts = "hide";

    /// <summary>The names of <see cref="ChannelRelayMode"/> in the API.</summary>
    internal static readonly IReadOnlyDictionary<ChannelRelayMode, string> RelayNames = new Dictionary<ChannelRelayMode, string>
    {
        [ChannelRelayMode.Confirm] = "confirm",
        [ChannelRelayMode.Auto] = "auto",
        [ChannelRelayMode.Off] = "off",
    };

    private static async Task<IResult> ChangeRelayAsync(
        string channel, ChannelRelayInput input, ClaimsPrincipal user, PersonalBlogs blogs, BlogsDbContext db, CancellationToken ct)
    {
        if (ProfileEndpoints.AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        var chosen = RelayNames
            .Where(m => string.Equals(m.Value, input?.Relay?.Trim(), StringComparison.OrdinalIgnoreCase))
            .Select(m => (ChannelRelayMode?)m.Key)
            .FirstOrDefault();
        if (chosen is not { } mode)
        {
            return ApiProblems.Validation(new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["relay"] = ["Что делать с новыми постами канала — confirm, auto или off."],
            });
        }

        var linked = await blogs.FindAsync(account, ct) is { } blog
            ? await db.Channels.SingleOrDefaultAsync(c => c.SubsiteId == blog.Id && c.Channel == channel, ct)
            : null;
        if (linked is null)
        {
            return ApiProblems.NotFound(detail: "У вашего блога нет такого канала.");
        }

        linked.ChangeRelayMode(mode);
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(View(linked));
    }

    private static async Task<IResult> ChangeOriginalLinkAsync(
        string channel,
        ChannelOriginalLinkInput input,
        ClaimsPrincipal user,
        PersonalBlogs blogs,
        BlogsDbContext db,
        CancellationToken ct)
    {
        if (ProfileEndpoints.AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        if (input?.Shown is not { } shown)
        {
            return ApiProblems.Validation(new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["shown"] = ["Показывать ли ссылку на оригинал — true или false."],
            });
        }

        var linked = await blogs.FindAsync(account, ct) is { } blog
            ? await db.Channels.SingleOrDefaultAsync(c => c.SubsiteId == blog.Id && c.Channel == channel, ct)
            : null;
        if (linked is null)
        {
            return ApiProblems.NotFound(detail: "У вашего блога нет такого канала.");
        }

        linked.ChangeOriginalLink(shown);
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(View(linked));
    }

    private static async Task<IResult> ChangeGuestCommentsAsync(
        string channel,
        ChannelGuestCommentsInput input,
        ClaimsPrincipal user,
        PersonalBlogs blogs,
        BlogsDbContext db,
        CancellationToken ct)
    {
        if (ProfileEndpoints.AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        if (input?.Taken is not { } taken)
        {
            return ApiProblems.Validation(new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["taken"] = ["Переносить ли комментарии из группы обсуждения — true или false."],
            });
        }

        var linked = await blogs.FindAsync(account, ct) is { } blog
            ? await db.Channels.SingleOrDefaultAsync(c => c.SubsiteId == blog.Id && c.Channel == channel, ct)
            : null;
        if (linked is null)
        {
            return ApiProblems.NotFound(detail: "У вашего блога нет такого канала.");
        }

        linked.ChangeGuestComments(taken);
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(View(linked));
    }

    private static async Task<IResult> ChangeAnnouncementsAsync(
        string channel,
        ChannelAnnouncementsInput input,
        ClaimsPrincipal user,
        PersonalBlogs blogs,
        BlogsDbContext db,
        CancellationToken ct)
    {
        if (ProfileEndpoints.AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        if (input?.Announced is not { } announced)
        {
            return ApiProblems.Validation(new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["announced"] = ["Анонсировать ли посты в канале — true или false."],
            });
        }

        if (await OwnChannelAsync(channel, account, blogs, db, ct) is not { } linked)
        {
            return ApiProblems.NotFound(detail: "У вашего блога нет такого канала.");
        }

        linked.ChangeAnnouncements(announced);
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(View(linked));
    }

    private static async Task<IResult> ChangeFilterAsync(
        string channel,
        ChannelFilterInput input,
        ClaimsPrincipal user,
        PersonalBlogs blogs,
        BlogsDbContext db,
        CancellationToken ct)
    {
        if (ProfileEndpoints.AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var hashtag = BlogChannelRules.NormalizeHashtag(input?.Hashtag, out var hashtagValid);
        if (!hashtagValid)
        {
            errors["hashtag"] = [$"Хэштег — буквы, цифры и _, не длиннее {BlogChannelRules.HashtagMaxLength} знаков."];
        }

        var kinds = BlogChannelRules.ParseKinds(input?.Kinds);
        if (kinds is null)
        {
            errors["kinds"] = ["Хотя бы один вид постов: text, photo, video, poll или file."];
        }

        if (input?.MinLength is not { } minLength || minLength < 0 || minLength > BlogChannelRules.MinLengthMax)
        {
            errors["minLength"] = [$"Наименьшая длина текста — от 0 до {BlogChannelRules.MinLengthMax} знаков."];
            minLength = 0;
        }

        if (errors.Count > 0)
        {
            return ApiProblems.Validation(errors);
        }

        if (await OwnChannelAsync(channel, account, blogs, db, ct) is not { } linked)
        {
            return ApiProblems.NotFound(detail: "У вашего блога нет такого канала.");
        }

        linked.ChangeFilter(new ChannelFilter(hashtag, kinds!.Value, minLength));
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(View(linked));
    }

    private static async Task<IResult> ChangeTopicAsync(
        string channel,
        ChannelTopicInput input,
        ClaimsPrincipal user,
        PersonalBlogs blogs,
        BlogsDbContext db,
        CancellationToken ct)
    {
        if (ProfileEndpoints.AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        // Any signed-in account posts in a topic the administration has not hidden (PostRules.MayPostIn).
        if (input?.TopicId is { } topicId
            && !await db.Subsites.AnyAsync(
                s => s.Id == topicId && s.Type == SubsiteType.Topic && !s.HiddenByAdmin && s.MergedIntoId == null, ct))
        {
            return ApiProblems.Validation(new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["topicId"] = ["Такой темы нет или в неё больше не пишут."],
            });
        }

        if (await OwnChannelAsync(channel, account, blogs, db, ct) is not { } linked)
        {
            return ApiProblems.NotFound(detail: "У вашего блога нет такого канала.");
        }

        linked.ChangeTopic(input?.TopicId);
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(View(linked));
    }

    private static async Task<BlogChannel?> OwnChannelAsync(
        string channel, Guid account, PersonalBlogs blogs, BlogsDbContext db, CancellationToken ct) =>
        await blogs.FindAsync(account, ct) is { } blog
            ? await db.Channels.SingleOrDefaultAsync(c => c.SubsiteId == blog.Id && c.Channel == channel, ct)
            : null;

    private static LinkedChannelView View(BlogChannel channel) => new(
        channel.Channel,
        channel.Url,
        channel.LinkedAt,
        RelayNames[channel.RelayMode],
        channel.ShowsOriginalLink,
        channel.TakesGuestComments,
        channel.TopicId,
        new ChannelFilterView(
            channel.FilterHashtag, BlogChannelRules.KindsOf(channel.FilterKinds), channel.FilterMinLength),
        channel.Announces);

    private static ChannelLinkRequestView View(ChannelLinkRequest request) => new(
        request.Code,
        request.ExpiresAt,
        request.Channel is { } seen ? new SeenChannelView(seen, request.ChannelTitle, request.ChannelUrl, request.SeenAt!.Value) : null);
}
