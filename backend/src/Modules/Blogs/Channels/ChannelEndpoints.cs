using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Platform.Http;
using Platform.Http.Problems;
using Platform.Modules.Blogs.Profiles;

namespace Platform.Modules.Blogs.Channels;

/// <summary>A channel linked to the blog.</summary>
/// <param name="Channel">The channel's identifier in Telegram.</param>
/// <param name="Url">The public link to the channel; <c>null</c> for a private one.</param>
public sealed record LinkedChannelView(string Channel, string? Url, DateTimeOffset LinkedAt);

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
            .Select(c => new LinkedChannelView(c.Channel, c.Url, c.LinkedAt))
            .ToListAsync(ct);
        var request = await db.ChannelLinkRequests.AsNoTracking().SingleOrDefaultAsync(r => r.SubsiteId == blog.Id, ct);
        return TypedResults.Ok(new OwnChannelsView(
            linked, request is null || request.IsExpired(time.GetUtcNow()) ? null : View(request)));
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
            ChannelLinkOutcome.Linked => TypedResults.Ok(new LinkedChannelView(channel!.Channel, channel.Url, channel.LinkedAt)),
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

    private static ChannelLinkRequestView View(ChannelLinkRequest request) => new(
        request.Code,
        request.ExpiresAt,
        request.Channel is { } seen ? new SeenChannelView(seen, request.ChannelTitle, request.ChannelUrl, request.SeenAt!.Value) : null);
}
