using System.Security.Claims;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using Platform.Modules.Identity.Access;
using Platform.Modules.Identity.Contracts;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Platform.Modules.Identity.SignIn;

/// <summary>
/// The two endpoints of the authorization code flow that need the platform's own rules. OpenIddict has already checked
/// the protocol before either runs: the client, the exact redirect address, PKCE with S256, the code and its verifier.
/// </summary>
internal static class AuthorizationEndpoint
{
    /// <summary>
    /// Issues a code to the person signed in at the provider (<see cref="IdentityModule.SessionScheme"/>). Without a
    /// session the person goes to the sign-in window and comes back here; with <c>prompt=none</c> the client gets
    /// <c>login_required</c> instead. A session older than the request's <c>max_age</c>, or than
    /// <see cref="OidcClients.AdminSignInMaxAge"/> for the admin panel, counts as none: the person signs in again, and the
    /// site's session is left alone. The admin panel gets codes only for moderators and above (#160, ADR-0170).
    /// </summary>
    public static async Task<IResult> Authorize(
        HttpContext context, AccessTokenAudience audience, AccountRoles roles, TimeProvider time)
    {
        var request = context.GetOpenIddictServerRequest()
            ?? throw new InvalidOperationException("The OpenID Connect request is missing.");
        var admin = request.ClientId == OidcClients.AdminClientId;
        var session = await context.AuthenticateAsync(IdentityModule.SessionScheme);
        var accountId = session.Succeeded && IsFresh(session.Properties.IssuedUtc, OidcClients.SignInMaxAge(request.ClientId, request.MaxAge), time)
            ? AccountOf(session.Principal)
            : null;
        Guid? sessionId = null;
        if (accountId is { } id && (sessionId = await ProviderSession.ResumeAsync(context, id, session.Principal)) is null)
        {
            // The account is gone, its password was reset since (ADR-0036) or the device was signed out from another
            // one (ADR-0078): the session means nothing any more.
            await context.SignOutAsync(IdentityModule.SessionScheme);
            accountId = null;
        }

        if (accountId is null)
        {
            if (request.HasPromptValue(PromptValues.None))
            {
                return Results.Forbid(
                    Error(Errors.LoginRequired, "The user is not signed in."),
                    [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
            }

            return Results.Challenge(
                new AuthenticationProperties { RedirectUri = context.Request.PathBase + context.Request.Path + context.Request.QueryString },
                [IdentityModule.SessionScheme]);
        }

        if (admin && !await MayUseAdminPanelAsync(roles, accountId.Value, context.RequestAborted))
        {
            return Results.Forbid(
                Error(Errors.AccessDenied, "The admin panel is for moderators and above."),
                [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
        }

        var identity = new ClaimsIdentity(
            OpenIddictServerAspNetCoreDefaults.AuthenticationScheme, Claims.Name, Claims.Role);
        // sub is the account_id (FR-ID-2): the only thing about the person a token says.
        identity.SetClaim(Claims.Subject, accountId.Value.ToString("D"));
        // sid is the device session (ADR-0078): ending it stops the refresh tokens at once, the access tokens soon.
        identity.SetClaim(ProviderSession.SessionClaim, sessionId!.Value.ToString("D"));
        var principal = new ClaimsPrincipal(identity);
        // offline_access asks for a refresh token (ADR-0024); nothing else is granted.
        principal.SetScopes(request.GetScopes().Intersect([Scopes.OpenId, Scopes.OfflineAccess]));
        principal.SetResources(audience.Value);
        principal.SetDestinations(static _ => [Destinations.AccessToken, Destinations.IdentityToken]);
        return Results.SignIn(principal, authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    /// <summary>
    /// Exchanges a code or a refresh token for tokens, unless the account was deleted after it was issued. OpenIddict has
    /// already redeemed the refresh token, issued for this client, and, when the token had been redeemed before (a
    /// stolen copy used after the leeway), revoked the whole authorization instead of running this (ADR-0024). The
    /// admin panel's tokens stop with the account's last role from moderator up (#160).
    /// </summary>
    public static async Task<IResult> Exchange(HttpContext context, AccountSessions sessions, AccountRoles roles)
    {
        var request = context.GetOpenIddictServerRequest()
            ?? throw new InvalidOperationException("The OpenID Connect request is missing.");
        if (!request.IsAuthorizationCodeGrantType() && !request.IsRefreshTokenGrantType())
        {
            return Results.Forbid(
                Error(Errors.UnsupportedGrantType, "Only the authorization code flow and refresh tokens are supported."),
                [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
        }

        var result = await context.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        if (result.Principal is not { } principal
            || AccountOf(principal) is not { } id
            || ProviderSession.SessionOf(principal) is not { } sessionId
            || !await sessions.TouchAsync(id, sessionId, context.RequestAborted)
            || (request.ClientId == OidcClients.AdminClientId && !await MayUseAdminPanelAsync(roles, id, context.RequestAborted)))
        {
            return Results.Forbid(
                Error(Errors.InvalidGrant, "The account or its session no longer exists."),
                [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
        }

        return Results.SignIn(principal, authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    /// <summary>
    /// Ends the person's session at the provider (RP-initiated logout, ADR-0024): the <see cref="IdentityModule.SessionScheme"/>
    /// cookie is removed, so the next sign-in asks who they are again. OpenIddict has already checked that
    /// <c>post_logout_redirect_uri</c> is one the client registered; without it the person lands on the home page.
    /// </summary>
    public static async Task<IResult> EndSession(HttpContext context)
    {
        await context.SignOutAsync(IdentityModule.SessionScheme);
        return Results.SignOut(
            new AuthenticationProperties { RedirectUri = "/" },
            [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
    }

    /// <summary>Whether a session signed in at <paramref name="signedInAt"/> is young enough for <paramref name="maxAge"/>.</summary>
    private static bool IsFresh(DateTimeOffset? signedInAt, TimeSpan? maxAge, TimeProvider time) =>
        maxAge is not { } limit || (signedInAt is { } at && time.GetUtcNow() - at <= limit);

    private static async Task<bool> MayUseAdminPanelAsync(AccountRoles roles, Guid accountId, CancellationToken ct) =>
        await roles.RankAsync(accountId, ct) >= Roles.RankOf(Roles.Moderator);

    private static Guid? AccountOf(ClaimsPrincipal? principal) =>
        Guid.TryParse(principal?.FindFirst(Claims.Subject)?.Value ?? principal?.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id)
            ? id
            : null;

    private static AuthenticationProperties Error(string error, string description) => new(new Dictionary<string, string?>
    {
        [OpenIddictServerAspNetCoreConstants.Properties.Error] = error,
        [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = description,
    });
}
