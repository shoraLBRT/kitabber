using System.Globalization;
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

namespace Platform.Modules.Media.UrlImports;

/// <summary>The body of <c>POST /api/v1/media/from-url</c>.</summary>
/// <param name="Url">The address of the picture: an absolute http(s) link of at most 2048 characters.</param>
public sealed record MediaFromUrlInput(string? Url);

/// <summary>
/// <c>POST /api/v1/media/from-url</c> (E06-09, ADR-0143): a signed-in account copies a picture from a link into the
/// storage; it becomes the caller's own upload and the answer is that of <c>POST /api/v1/media</c>. A link that breaks
/// the URL rules is a validation error; a link that cannot be read — inside the network, unreachable, too slow — gets one
/// answer, <c>media_url_unavailable</c>, so it tells nothing about the network behind the server.
/// </summary>
public sealed class UrlImportEndpoints : IApiEndpoints
{
    /// <summary>The link could not be read (422).</summary>
    public const string UnavailableCode = "media_url_unavailable";

    public void MapV1(IEndpointRouteBuilder v1)
    {
        v1.MapPost("/media/from-url", ImportAsync)
            .RequiresUnrestrictedAccount()
            .WithTags("Media")
            .RequireAuthorization()
            .WithRateLimit(UrlImportSettings.Policy)
            .Produces<UploadedMedia>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .WithName("UploadMediaFromUrl")
            .WithDescription("url is an absolute http(s) link of at most 2048 characters, without a user name, on " +
                "port 80 or 443. The server downloads it with a timeout, never inside its own network, up to the " +
                "image upload limit; the bytes, not the Content-Type, must be a JPEG, PNG, WebP or GIF picture.")
            .WithSummary("Upload a picture by its link: the server copies it into the storage");
    }

    private static async Task<IResult> ImportAsync(
        MediaFromUrlInput? input,
        ClaimsPrincipal user,
        MediaImports imports,
        LinkPreviewSettings links,
        CancellationToken ct)
    {
        if (UploadEndpoints.AccountOf(user) is not { } accountId)
        {
            return TypedResults.Unauthorized();
        }

        if (LinkUrls.Parse(input?.Url, links) is not { } url)
        {
            return ApiProblems.Validation(new Dictionary<string, string[]>
            {
                ["url"] = ["Вставьте адрес картинки: ссылку http или https без имени пользователя, не длиннее 2048 символов."],
            });
        }

        var result = await imports.ImportAsync(accountId, url, ct);
        if (result.File is { } file)
        {
            return TypedResults.Created((string?)null, UploadEndpoints.View(file));
        }

        return result.Failure switch
        {
            MediaImportFailure.TooLarge => ApiProblems.Problem(
                StatusCodes.Status413PayloadTooLarge,
                UploadEndpoints.TooLargeCode,
                "Payload too large",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Картинка больше {UploadEndpoints.MegabytesOf(result.Limit)} МБ — предела для изображений.")),
            MediaImportFailure.UnsupportedType => ApiProblems.Problem(
                StatusCodes.Status415UnsupportedMediaType,
                UploadEndpoints.UnsupportedTypeCode,
                "Unsupported media type",
                "По ссылке не картинка: подходят JPEG, PNG, WebP и GIF."),
            _ => ApiProblems.Problem(
                StatusCodes.Status422UnprocessableEntity,
                UnavailableCode,
                "The link could not be read",
                "Не удалось загрузить картинку по этой ссылке."),
        };
    }
}
