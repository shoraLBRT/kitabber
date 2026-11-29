using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Platform.Http;
using Platform.Http.Problems;
using Platform.Http.RateLimiting;
using Platform.Modules.Media.Uploads;

namespace Platform.Modules.Media.LinkPreviews;

/// <summary>
/// <c>GET /api/v1/link-preview?url=</c> (E06-10, ADR-0138): the card of a link for a signed-in author, read by the
/// server under the SSRF rules and kept in the cache. A link that breaks the URL rules is a validation error; any link
/// without a preview — unreachable, inside, too slow, not a page — gets the same <c>link_preview_unavailable</c>, so the
/// answer tells nothing about the network behind the server.
/// </summary>
public sealed class LinkPreviewEndpoints : IApiEndpoints
{
    public const string UnavailableCode = "link_preview_unavailable";

    public void MapV1(IEndpointRouteBuilder v1)
    {
        v1.MapGet("/link-preview", GetAsync)
            .WithTags("Media")
            .RequireAuthorization()
            .WithRateLimit(LinkPreviewSettings.Policy)
            .Produces<LinkPreview>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .WithName("GetLinkPreview")
            .WithDescription("url is an absolute http(s) link of at most 2048 characters, without a user name, on " +
                "port 80 or 443. The server reads it with a timeout and a size cap, never inside its own network; " +
                "YouTube, Vimeo and X are asked through oEmbed, other sites by their Open Graph tags.")
            .WithSummary("The preview card of a link: title, description, site, picture and, for a video, the player");
    }

    private static async Task<IResult> GetAsync(
        string? url, ClaimsPrincipal user, LinkPreviewCache previews, LinkPreviewSettings settings, CancellationToken ct)
    {
        if (UploadEndpoints.AccountOf(user) is null)
        {
            return TypedResults.Unauthorized();
        }

        if (LinkUrls.Parse(url, settings) is not { } link)
        {
            return ApiProblems.Validation(new Dictionary<string, string[]>
            {
                ["url"] = ["An absolute http(s) link without a user name, on an allowed port, of at most 2048 characters."],
            });
        }

        return await previews.GetAsync(link, ct) is { } preview
            ? TypedResults.Ok(preview)
            : ApiProblems.Problem(StatusCodes.Status422UnprocessableEntity, UnavailableCode, "The link has no preview");
    }
}
