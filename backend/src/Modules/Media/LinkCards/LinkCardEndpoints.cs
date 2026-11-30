using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Platform.Http;
using Platform.Http.Problems;
using Platform.Http.RateLimiting;
using Platform.Modules.Media.Contracts;
using Platform.Modules.Media.LinkPreviews;
using Platform.Modules.Media.Uploads;

namespace Platform.Modules.Media.LinkCards;

/// <summary>The body of <c>POST /api/v1/link-cards</c>.</summary>
/// <param name="Url">The link: an absolute http(s) address of at most 2048 characters.</param>
public sealed record LinkCardInput(string? Url);

/// <summary>The card of a link for the editor (E05-13, ADR-0144).</summary>
/// <param name="Url">The link without its fragment.</param>
/// <param name="Host">The host of the link.</param>
/// <param name="Title">The title of the page.</param>
/// <param name="Description">The description of the page.</param>
/// <param name="SiteName">The site's name.</param>
/// <param name="Image">The copied picture, an image upload of the caller, for the block's <c>image</c>; null without one.</param>
/// <param name="ImageUrl">A signed delivery link of the picture (ADR-0037), 640 pixels wide, for the editor's preview.</param>
public sealed record LinkCardView(
    string Url, string Host, string? Title, string? Description, string? SiteName, Guid? Image, string? ImageUrl);

/// <summary>
/// <c>POST /api/v1/link-cards</c> (E05-13, ADR-0144): the editor's card of a link, made by the server as on saving a
/// post — the page read under the SSRF rules of ADR-0138, its picture copied as the caller's upload — so the author
/// sees what readers will. A link without a preview gets <c>link_card_unavailable</c>: the block stays a plain address.
/// </summary>
public sealed class LinkCardEndpoints : IApiEndpoints
{
    /// <summary>The link has no preview (422): it stays a plain address.</summary>
    public const string UnavailableCode = "link_card_unavailable";

    /// <summary>The width of the picture in the editor's preview: the card's picture column at density 2.</summary>
    public static readonly ImageVariant PreviewVariant = ImageVariant.ToWidth(640, ImageFormat.WebP);

    public void MapV1(IEndpointRouteBuilder v1)
    {
        v1.MapPost("/link-cards", MakeAsync)
            .RequiresUnrestrictedAccount()
            .WithTags("Media")
            .RequireAuthorization()
            .WithRateLimit(LinkPreviewSettings.Policy)
            .Produces<LinkCardView>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .WithName("MakeLinkCard")
            .WithDescription("url is an absolute http(s) link of at most 2048 characters, without a user name, on " +
                "port 80 or 443. The server reads it as GET /link-preview does and copies its picture into the " +
                "storage as the caller's image upload; the card is kept for the caller, and saving a post fills its " +
                "link blocks from it.")
            .WithSummary("The card of a link for the editor: title, description, site and the picture copied by the server");
    }

    private static async Task<IResult> MakeAsync(
        LinkCardInput? input,
        ClaimsPrincipal user,
        ILinkCards cards,
        IMediaLibrary media,
        LinkPreviewSettings settings,
        CancellationToken ct)
    {
        if (UploadEndpoints.AccountOf(user) is not { } accountId)
        {
            return TypedResults.Unauthorized();
        }

        if (LinkUrls.Parse(input?.Url, settings) is not { } link)
        {
            return ApiProblems.Validation(new Dictionary<string, string[]>
            {
                ["url"] = ["Вставьте ссылку http или https без имени пользователя, не длиннее 2048 символов."],
            });
        }

        if (await cards.ResolveAsync(accountId, link, ct) is not { } card)
        {
            return ApiProblems.Problem(StatusCodes.Status422UnprocessableEntity, UnavailableCode, "The link has no card");
        }

        string? imageUrl = null;
        if (card.ImageMediaId is { } image
            && (await media.ImageUrlsAsync([image], PreviewVariant, ct)).TryGetValue(image, out var delivery))
        {
            imageUrl = delivery.AbsoluteUri;
        }

        return TypedResults.Ok(new LinkCardView(
            card.Url, card.Host, card.Title, card.Description, card.SiteName, card.ImageMediaId, imageUrl));
    }
}
