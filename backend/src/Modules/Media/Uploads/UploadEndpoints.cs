using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Platform.Http;
using Platform.Http.Problems;
using Platform.Modules.Media.Contracts;
using Platform.Modules.Media.Videos;

namespace Platform.Modules.Media.Uploads;

/// <summary>An uploaded file as the API returns it.</summary>
/// <param name="Id">The file's identifier: posts and comments refer to it.</param>
/// <param name="Kind"><c>image</c>, <c>video</c>, <c>audio</c> or <c>file</c>.</param>
/// <param name="ContentType">The MIME type recognised by content.</param>
/// <param name="Size">The size in bytes.</param>
/// <param name="FileName">The name the file had on the device, or <c>null</c>.</param>
/// <param name="CreatedAt">When it was uploaded.</param>
/// <param name="Preview">
/// For an image, its dominant colour and tiny blurred stand-in (ADR-0067); <c>null</c> for other files and for an
/// image that could not be decoded.
/// </param>
/// <param name="Video">
/// For a video, its processing (E06-06, ADR-0135): it starts <c>pending</c>; the owner's pages then hear
/// <c>media.video</c> with each step. <c>null</c> for other files.
/// </param>
/// <param name="Width">The width of a picture of a private message as it is stored (ADR-0215); <c>null</c> for other files.</param>
/// <param name="Height">The height of a picture of a private message as it is stored; <c>null</c> for other files.</param>
public sealed record UploadedMedia(
    Guid Id,
    string Kind,
    string ContentType,
    long Size,
    string? FileName,
    DateTimeOffset CreatedAt,
    ImagePreview? Preview,
    VideoState? Video = null,
    int? Width = null,
    int? Height = null);

/// <summary>
/// <c>POST /api/v1/media</c> (FR-MEDIA, ADR-0030): a signed-in account uploads one file as <c>multipart/form-data</c>
/// in the field <c>file</c>. The content decides the type; the limits of <c>Media:MaxBytes:*</c> the size.
/// </summary>
public sealed class UploadEndpoints(MediaLimits limits) : IApiEndpoints
{
    /// <summary>The content matches no accepted format (415).</summary>
    public const string UnsupportedTypeCode = "media_type_unsupported";

    /// <summary>The name's extension belongs to another format than the content (415).</summary>
    public const string ExtensionMismatchCode = "media_extension_mismatch";

    /// <summary>The file is larger than the limit of its kind (413).</summary>
    public const string TooLargeCode = "media_too_large";

    // Room for the multipart boundaries and part headers around the largest file.
    private const long _multipartOverhead = 64 * 1024;

    public void MapV1(IEndpointRouteBuilder v1)
    {
        var bodyLimit = limits.Largest + _multipartOverhead;
        v1.MapPost("/media", UploadAsync)
            .RequiresUnrestrictedAccount()
            .WithTags("Media")
            .RequireAuthorization()
            // The API signs requests in by bearer token (ADR-0018), never by a cookie alone: no CSRF to guard against.
            .DisableAntiforgery()
            .WithMetadata(new RequestBodyLimit(bodyLimit))
            .WithFormOptions(multipartBodyLengthLimit: bodyLimit)
            .Produces<UploadedMedia>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .WithName("UploadMedia")
            .WithSummary("Upload a file: an image, a video, audio or a document, checked by its content");

        var imageLimit = limits.Image + _multipartOverhead;
        v1.MapPost("/media/private", UploadPrivateAsync)
            .RequiresUnrestrictedAccount(AccountWrite.Messages)
            .WithTags("Media")
            .RequireAuthorization()
            .DisableAntiforgery()
            .WithMetadata(new RequestBodyLimit(imageLimit))
            .WithFormOptions(multipartBodyLengthLimit: imageLimit)
            .Produces<UploadedMedia>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .WithName("UploadPrivateImage")
            .WithSummary("Upload a picture for a private message: it has no public link and no other content may use it");
    }

    private static async Task<IResult> UploadAsync(
        [FromForm] IFormFile? file, ClaimsPrincipal user, MediaUploads uploads, CancellationToken ct)
    {
        if (AccountOf(user) is not { } accountId)
        {
            return TypedResults.Unauthorized();
        }

        if (file is null || file.Length == 0)
        {
            return EmptyFile();
        }

        await using var content = file.OpenReadStream();
        return Answer(
            await uploads.UploadAsync(accountId, file.FileName, content, file.Length, ct),
            "Такой тип файла не поддерживается: JPEG, PNG, WebP, GIF, MP4, MOV, WebM, MP3, M4A, OGG, WAV, FLAC, "
                + "PDF, TXT, DOCX, XLSX, PPTX, ODT, ODS, ODP, EPUB, ZIP или 7Z.");
    }

    private static async Task<IResult> UploadPrivateAsync(
        [FromForm] IFormFile? file, ClaimsPrincipal user, MediaUploads uploads, CancellationToken ct)
    {
        if (AccountOf(user) is not { } accountId)
        {
            return TypedResults.Unauthorized();
        }

        if (file is null || file.Length == 0)
        {
            return EmptyFile();
        }

        await using var content = file.OpenReadStream();
        return Answer(
            await uploads.UploadPrivateImageAsync(accountId, file.FileName, content, file.Length, ct),
            "К сообщению можно прикрепить только изображение: JPEG, PNG, WebP или GIF.");
    }

    private static IResult Answer(UploadResult result, string unsupported)
    {
        if (result.File is { } saved)
        {
            return TypedResults.Created((string?)null, View(saved, result.Video));
        }

        var check = result.Check;
        return check.Refusal switch
        {
            UploadRefusal.TooLarge => ApiProblems.Problem(
                StatusCodes.Status413PayloadTooLarge,
                TooLargeCode,
                "Payload too large",
                string.Create(CultureInfo.InvariantCulture, $"Файл больше {MegabytesOf(check.Limit)} МБ — предела для этого типа.")),
            UploadRefusal.ExtensionMismatch => ApiProblems.Problem(
                StatusCodes.Status415UnsupportedMediaType,
                ExtensionMismatchCode,
                "Unsupported media type",
                $"Расширение файла не совпадает с содержимым: это {check.Format!.Extensions[0].ToUpperInvariant()}."),
            UploadRefusal.UnsupportedType => ApiProblems.Problem(
                StatusCodes.Status415UnsupportedMediaType,
                UnsupportedTypeCode,
                "Unsupported media type",
                unsupported),
            _ => EmptyFile(),
        };
    }

    private static IResult EmptyFile() => ApiProblems.Validation(new Dictionary<string, string[]>
    {
        ["file"] = ["Выберите непустой файл."],
    });

    internal static UploadedMedia View(MediaFile file, MediaVideo? video = null) => new(
        file.Id,
        file.Kind.ToString().ToLowerInvariant(),
        file.ContentType,
        file.Size,
        file.FileName,
        file.CreatedAt,
        file is { PreviewColor: { } color, PreviewImage: { } image } ? ImagePreview.FromWebP(color, image) : null,
        video is null ? null : VideoState.Of(video),
        file.Width,
        file.Height);

    internal static string MegabytesOf(long bytes) =>
        Math.Round(bytes / (double)MediaLimits.Megabyte, 1).ToString("0.#", CultureInfo.InvariantCulture);

    // The account of a signed-in request: the sub claim of the access token (FR-ID-2).
    internal static Guid? AccountOf(ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true
        && Guid.TryParse((user.FindFirst("sub") ?? user.FindFirst(ClaimTypes.NameIdentifier))?.Value, out var id)
            ? id
            : null;

    private sealed class RequestBodyLimit(long bytes) : IRequestSizeLimitMetadata
    {
        public long? MaxRequestBodySize => bytes;
    }
}
