using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Platform.Http;
using Platform.Http.Problems;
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
public sealed record LinkedChannelView(
    string Channel, string? Url, DateTimeOffset LinkedAt, string Relay, bool OriginalLink, bool GuestComments);

/// <summary>The author's choice to carry the comments of the channel's discussion group over (FR-TG-6).</summary>
/// <param name="Taken"><c>true</c> — new comments of the group appear under the posts as guest ones, <c>false</c> — they do not.</param>
public sealed record ChannelGuestCommentsInput(bool? Taken);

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
            .WithName("UnlinkChannel")
            .WithSummary("Unlinks a channel of the signed-in account's blog: its posts are no longer carried over");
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
        string channel, ClaimsPrincipal user, PersonalBlogs blogs, ChannelLinks links, CancellationToken ct)
    {
        if (ProfileEndpoints.AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        return await blogs.FindAsync(account, ct) is { } blog && await links.UnlinkAsync(blog.Id, channel, ct)
            ? TypedResults.NoContent()
            : ApiProblems.NotFound(detail: "У вашего блога нет такого канала.");
    }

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

    private static LinkedChannelView View(BlogChannel channel) => new(
        channel.Channel,
        channel.Url,
        channel.LinkedAt,
        RelayNames[channel.RelayMode],
        channel.ShowsOriginalLink,
        channel.TakesGuestComments);

    private static ChannelLinkRequestView View(ChannelLinkRequest request) => new(
        request.Code,
        request.ExpiresAt,
        request.Channel is { } seen ? new SeenChannelView(seen, request.ChannelTitle, request.ChannelUrl, request.SeenAt!.Value) : null);
}
