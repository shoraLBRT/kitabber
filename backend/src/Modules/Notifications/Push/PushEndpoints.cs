using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Platform.Http;
using Platform.Http.Outbound;
using Platform.Http.Problems;

namespace Platform.Modules.Notifications.Push;

/// <summary>The public VAPID key the browser subscribes with (E12-06, ADR-0200).</summary>
/// <param name="PublicKey">base64url of the uncompressed P-256 point.</param>
public sealed record WebPushKeyView(string PublicKey);

/// <summary>The keys of a browser's subscription, as <c>PushSubscription.toJSON()</c> gives them.</summary>
public sealed record WebPushKeysRequest(string? P256dh, string? Auth);

/// <summary>A browser's subscription to push, as <c>PushSubscription.toJSON()</c> gives it (E12-06).</summary>
/// <param name="Endpoint">The push service's address of the browser, an <c>https:</c> URL.</param>
/// <param name="Keys">The browser's public key and authentication secret.</param>
public sealed record WebPushSubscribeRequest(string? Endpoint, WebPushKeysRequest? Keys);

/// <summary>The browser that no longer takes push.</summary>
/// <param name="Endpoint">The push service's address of the browser.</param>
public sealed record WebPushUnsubscribeRequest(string? Endpoint);

/// <summary>
/// Browser push in the API host (E12-06, FR-NOTIFY, ADR-0200): the public key the browser subscribes with, the
/// subscription of the signed-in account's browser after the person pressed «Включить», and its removal. The same
/// browser saved again keeps one row, now the account's that saved it last. With push off the key is 404 and nothing is
/// saved.
/// </summary>
public sealed class PushEndpoints : IApiEndpoints
{
    public void MapV1(IEndpointRouteBuilder v1)
    {
        v1.MapGet("/notifications/push/key", GetKey)
            .WithTags("Notifications")
            .AllowAnonymous()
            .Produces<WebPushKeyView>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetWebPushKey")
            .WithSummary("The public VAPID key browsers subscribe to push with; 404 when push is off");
        var own = v1.MapGroup("/notifications/me/push-subscriptions").WithTags("Notifications").RequireAuthorization();
        own.MapPost("/", SubscribeAsync)
            .AllowedWhileRestricted("Taking one's own notifications is part of reading.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("SubscribeOwnWebPush")
            .WithSummary("Saves the browser's push subscription for the signed-in account");
        own.MapPost("/remove", UnsubscribeAsync)
            .AllowedWhileRestricted("Turning one's own notifications off is part of reading.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("UnsubscribeOwnWebPush")
            .WithSummary("Deletes the browser's push subscription of the signed-in account");
    }

    /// <summary>The problems of a subscription, empty when it is valid.</summary>
    public static Dictionary<string, string[]> SubscribeProblems(WebPushSubscribeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var problems = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (EndpointProblem(request.Endpoint) is { } endpoint)
        {
            problems["endpoint"] = [endpoint];
        }

        if (KeyProblem(request.Keys?.P256dh) is { } p256dh)
        {
            problems["keys.p256dh"] = [p256dh];
        }

        if (KeyProblem(request.Keys?.Auth) is { } auth)
        {
            problems["keys.auth"] = [auth];
        }

        return problems;
    }

    /// <summary>
    /// The problem of a push service's address, or <c>null</c>: an absolute <c>https:</c> URL of a sane length on the
    /// standard port, with no user name, whose host is a name or a public address (E17-06, ADR-0263). The server posts
    /// to it, so an address inside the network is refused here, and a name that resolves inside is refused by the
    /// sender's connection.
    /// </summary>
    public static string? EndpointProblem(string? endpoint) =>
        string.IsNullOrWhiteSpace(endpoint) ? "Give the push service's address."
        : endpoint.Length > WebPushSubscription.EndpointMaxLength
            ? $"The address is longer than {WebPushSubscription.EndpointMaxLength} characters."
        : !Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
            ? "The address is not an https: URL."
        : uri.UserInfo.Length > 0 || uri.Port != 443 || !IsPublicHost(uri)
            ? "The address is not a push service's."
        : null;

    private static bool IsPublicHost(Uri uri) => uri.HostNameType switch
    {
        UriHostNameType.Dns => !uri.IsLoopback && uri.IdnHost.Contains('.', StringComparison.Ordinal),
        UriHostNameType.IPv4 or UriHostNameType.IPv6 =>
            IPAddress.TryParse(uri.IdnHost.Trim('[', ']'), out var address) && PublicAddresses.IsPublic(address),
        _ => false,
    };

    private static string? KeyProblem(string? key) =>
        string.IsNullOrEmpty(key) ? "Give the key."
        : key.Length > WebPushSubscription.KeyMaxLength ? $"The key is longer than {WebPushSubscription.KeyMaxLength} characters."
        : key.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '=')) ? "The key is not base64url."
        : null;

    private static IResult GetKey(WebPushSettings settings, HttpContext http)
    {
        if (!settings.Enabled || string.IsNullOrEmpty(settings.PublicKey))
        {
            return ApiProblems.NotFound(detail: "Browser push is off.");
        }

        http.Response.Headers.CacheControl = "public, max-age=3600";
        return TypedResults.Ok(new WebPushKeyView(settings.PublicKey));
    }

    private static async Task<IResult> SubscribeAsync(
        WebPushSubscribeRequest request,
        ClaimsPrincipal user,
        WebPushSettings settings,
        NotificationsDbContext db,
        TimeProvider time,
        CancellationToken ct)
    {
        if (AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        if (!settings.Enabled)
        {
            return ApiProblems.NotFound(detail: "Browser push is off.");
        }

        if (SubscribeProblems(request) is { Count: > 0 } problems)
        {
            return ApiProblems.Validation(problems);
        }

        var endpoint = request.Endpoint!;
        var browser = await db.PushSubscriptions.SingleOrDefaultAsync(s => s.Endpoint == endpoint, ct);
        if (browser is null)
        {
            var now = time.GetUtcNow();
            db.PushSubscriptions.Add(browser = new WebPushSubscription
            {
                Id = Guid.CreateVersion7(now),
                Endpoint = endpoint,
                CreatedAt = now,
            });
        }

        // The same browser after another person signed in on it takes their notifications from now on.
        browser.AccountId = account;
        browser.P256dh = request.Keys!.P256dh!;
        browser.Auth = request.Keys.Auth!;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // The same browser saved twice at once: the other request saved it, and a retry finds the row.
            return ApiProblems.Conflict(detail: "The subscription is being saved by another request; try again.");
        }

        return TypedResults.NoContent();
    }

    private static async Task<IResult> UnsubscribeAsync(
        WebPushUnsubscribeRequest request, ClaimsPrincipal user, NotificationsDbContext db, CancellationToken ct)
    {
        if (AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        if (EndpointProblem(request.Endpoint) is { } problem)
        {
            return ApiProblems.Validation(new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["endpoint"] = [problem],
            });
        }

        // Another's subscription is not touched; a repeat finds nothing and still answers 204.
        await db.PushSubscriptions
            .Where(s => s.AccountId == account && s.Endpoint == request.Endpoint)
            .ExecuteDeleteAsync(ct);
        return TypedResults.NoContent();
    }

    // The account of a signed-in request: the sub claim of the access token (FR-ID-2).
    private static Guid? AccountOf(ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true
        && Guid.TryParse((user.FindFirst("sub") ?? user.FindFirst(ClaimTypes.NameIdentifier))?.Value, out var id)
            ? id
            : null;
}
