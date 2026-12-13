using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Platform.Testing.Api;

namespace Platform.Api.Tests;

/// <summary>
/// The inventory of who may call what (E17-06, docs/SECURITY_AUDIT.md): every endpoint of the app either requires
/// authorization, says <c>AllowAnonymous()</c> on purpose, or is on the list of public endpoints below. A new endpoint
/// that forgot <c>RequireAuthorization()</c> fails here instead of becoming public by default; a public one is added
/// to the list in the same PR, where the review sees it.
/// </summary>
public sealed class EndpointAuthorizationInventoryTests
{
    /// <summary>Endpoints anyone may call without a mark: public reads, probes, OpenIddict's own and view counters.</summary>
    private static readonly HashSet<string> _public = new(StringComparer.Ordinal)
    {
        // Probes and metrics; /metrics is not routed by the edge proxy (ADR-0015).
        "* /health/live",
        "* /health/ready",
        "* /metrics",
        "GET /openapi/{documentName}.json",

        // OpenIddict's endpoints check the client, the code, PKCE and the session themselves (ADR-0002).
        "GET,POST /connect/authorize",
        "GET,POST /connect/endsession",
        "POST /connect/token",

        // Reading statistics of a guest too (ADR-0016 limits them per address).
        "POST /api/v1/posts/{id:guid}/open",
        "POST /api/v1/posts/{id:guid}/read-through",
        "POST /api/v1/posts/{id:guid}/reading",
        "POST /api/v1/posts/impressions",

        // Public reads of a public platform; each filters what a guest may not see itself.
        "GET /api/v1/blogs/{id:guid}/subscribers",
        "GET /api/v1/blogs/{id:guid}/subscriptions",
        "GET /api/v1/comments/{id:guid}/branch",
        "GET /api/v1/comments/{id:guid}/place",
        "GET /api/v1/comments/{id:guid}/reactors",
        "GET /api/v1/comments/blogs/{blogId:guid}",
        "GET /api/v1/comments/popular",
        "GET /api/v1/feature-flags",
        "GET /api/v1/feeds/blogs/{blogId:guid}",
        "GET /api/v1/feeds/editorial",
        "GET /api/v1/feeds/fresh",
        "GET /api/v1/feeds/popular",
        "GET /api/v1/feeds/tags/{tag}",
        "GET /api/v1/feeds/top/{period}",
        "GET /api/v1/gifs/preview",
        "GET /api/v1/gifs/status",
        "GET /api/v1/pages/{slug}",
        "GET /api/v1/polls/{id:guid}/",
        "GET /api/v1/posts/{id:guid}",
        "GET /api/v1/posts/{id:guid}/audio",
        "GET /api/v1/posts/{id:guid}/recommendations",
        "GET /api/v1/posts/{id:guid}/replies",
        "GET /api/v1/posts/{id:guid}/reposts",
        "GET /api/v1/posts/{id:guid}/summary",
        "GET /api/v1/posts/{postId:guid}/comments/",
        "GET /api/v1/posts/{postId:guid}/reactions",
        "GET /api/v1/posts/{postId:guid}/reactors",
        "GET /api/v1/profiles/{id:guid}",
        "GET /api/v1/profiles/by-account/{accountId:guid}",
        "GET /api/v1/profiles/by-nickname/{nickname}",
        "GET /api/v1/rating/blogs",
        "GET /api/v1/rating/blogs/interesting",
        "GET /api/v1/reactions/set",
        "GET /api/v1/recommendations",
        "GET /api/v1/search/blogs",
        "GET /api/v1/search/posts",
        "GET /api/v1/search/suggestions",
        "GET /api/v1/sitemap/blogs/",
        "GET /api/v1/sitemap/blogs/{number:int}",
        "GET /api/v1/sitemap/posts/",
        "GET /api/v1/sitemap/posts/{month}/{number:int}",
        "GET /api/v1/topics/",
        "GET /api/v1/topics/{id:guid}/management",
        "GET /api/v1/topics/catalog",
        "GET /api/v1/topics/menu",
    };

    /// <summary>Route prefixes of staff tools: nothing under them may be public in any way.</summary>
    private static readonly string[] _staffOnly = ["/api/v1/admin", "/api/v1/moderation"];

    [Fact]
    public void EveryEndpointHasAnExplicitAccessRule()
    {
        var endpoints = Endpoints();
        var unmarked = endpoints
            .Where(e => !Authorized(e) && !Anonymous(e))
            .Select(Describe)
            .Where(d => !_public.Contains(d))
            .Order()
            .ToList();

        Assert.True(endpoints.Count > _public.Count, "The app maps no endpoints beyond the public list.");
        Assert.True(unmarked.Count == 0,
            "Endpoints with neither RequireAuthorization() nor AllowAnonymous() and not on the public list:\n"
            + string.Join('\n', unmarked));
    }

    [Fact]
    public void ThePublicListHasNoStaleOrMarkedEntries()
    {
        var unmarked = Endpoints().Where(e => !Authorized(e) && !Anonymous(e)).Select(Describe).ToHashSet();
        var stale = _public.Where(d => !unmarked.Contains(d)).Order().ToList();

        Assert.True(stale.Count == 0,
            "On the public list but no longer an unmarked endpoint (gone, or now marked):\n" + string.Join('\n', stale));
    }

    [Fact]
    public void NoEndpointIsBothAuthorizedAndAnonymous()
    {
        // AllowAnonymous wins over RequireAuthorization: one endpoint with both is public whatever it looks like.
        var both = Endpoints().Where(e => Anonymous(e) && Authorized(e)).Select(Describe).Order().ToList();

        Assert.True(both.Count == 0, "Endpoints with both AllowAnonymous() and RequireAuthorization():\n" + string.Join('\n', both));
    }

    [Fact]
    public void StaffToolsAreNeverPublic()
    {
        var staff = Endpoints()
            .Where(e => _staffOnly.Any(p => e.RoutePattern.RawText?.StartsWith(p, StringComparison.OrdinalIgnoreCase) == true))
            .ToList();
        var open = staff.Where(e => !Authorized(e) || Anonymous(e)).Select(Describe).Order().ToList();

        Assert.True(open.Count == 0, "Staff endpoints a guest may call:\n" + string.Join('\n', open));
    }

    private static List<RouteEndpoint> Endpoints()
    {
        using var factory = new PlatformApiFactory();
        using var client = factory.CreateClient();
        return factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();
    }

    private static bool Authorized(RouteEndpoint endpoint) => endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Count > 0;

    private static bool Anonymous(RouteEndpoint endpoint) => endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null;

    private static string Describe(RouteEndpoint endpoint) =>
        $"{string.Join(',', endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["*"])} {endpoint.RoutePattern.RawText}";
}
