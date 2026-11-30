using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;
using Platform.Http;
using Platform.Http.Problems;
using Platform.Modules.Media.Scanning;
using Platform.Modules.Media.Storage;
using Platform.Modules.Media.Uploads;

namespace Platform.Modules.Media.Attachments;

/// <summary>
/// The audio and the attached files of posts (E05-18, ADR-0158), served to anyone as the files of a published post
/// are public: <c>GET /api/v1/media/{id}/audio</c> gives an audio file to the player in byte ranges, so it can seek;
/// <c>GET /api/v1/media/{id}/file</c> gives an attached file as a download under its original, cleaned name. A
/// download is never opened by the browser: <c>Content-Disposition: attachment</c>, <c>nosniff</c> and a sandbox
/// policy keep a document from running anything on the API's origin. A file never changes, so the answers are cached
/// for a year — once the antivirus has answered (ADR-0182); an infected file is not found.
/// </summary>
public sealed class AttachmentEndpoints : IApiEndpoints
{
    /// <summary>The policy of a download: whatever a browser opens it as, it runs no script and reaches nothing.</summary>
    public const string DownloadPolicy = "sandbox; default-src 'none'";

    public void MapV1(IEndpointRouteBuilder v1)
    {
        v1.MapGet("/media/{id:guid}/audio", AudioAsync)
            .WithTags("Media")
            .AllowAnonymous()
            .Produces(StatusCodes.Status200OK, contentType: "audio/mpeg")
            .Produces(StatusCodes.Status206PartialContent, contentType: "audio/mpeg")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetAudioFile")
            .WithSummary("An uploaded audio file for the player, in byte ranges");
        v1.MapGet("/media/{id:guid}/file", DownloadAsync)
            .WithTags("Media")
            .AllowAnonymous()
            .Produces(StatusCodes.Status200OK, contentType: "application/octet-stream")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("DownloadFile")
            .WithSummary("An attached file as a download under its original name");
    }

    /// <summary>
    /// The name a download is saved under: the original name (already without a path and control characters, at most
    /// <see cref="MediaFile.FileNameMaxLength"/> long), with the format's extension when it had none; <c>file</c> and
    /// the extension when the upload came without a name.
    /// </summary>
    public static string DownloadName(string? fileName, string contentType)
    {
        var extension = FileFormats.All.FirstOrDefault(f => f.ContentType == contentType)?.Extensions[0];
        var name = string.IsNullOrWhiteSpace(fileName) ? "file" : fileName.Trim();
        return extension is null || Path.GetExtension(name).Length > 1 ? name : $"{name}.{extension}";
    }

    private static Task<IResult> AudioAsync(Guid id, HttpContext http, MediaDbContext db, IObjectStorage storage, CancellationToken ct) =>
        ServeAsync(id, MediaKind.Audio, http, db, storage, download: false, ct);

    private static Task<IResult> DownloadAsync(Guid id, HttpContext http, MediaDbContext db, IObjectStorage storage, CancellationToken ct) =>
        ServeAsync(id, MediaKind.File, http, db, storage, download: true, ct);

    private static async Task<IResult> ServeAsync(
        Guid id, MediaKind kind, HttpContext http, MediaDbContext db, IObjectStorage storage, bool download, CancellationToken ct)
    {
        var file = await db.Files.AsNoTracking().SingleOrDefaultAsync(f => f.Id == id && f.Kind == kind && f.Scan != ScanStatus.Infected, ct);
        if (file is null)
        {
            return ApiProblems.NotFound();
        }

        var headers = http.Response.Headers;
        // Until the antivirus has answered (ADR-0182) nothing keeps the file: an infected one must stop being served.
        headers[HeaderNames.CacheControl] = file.Scan == ScanStatus.Pending ? "no-store" : "public, max-age=31536000, immutable";
        headers[HeaderNames.XContentTypeOptions] = "nosniff";
        var content = new StoredObjectStream(storage, file.StorageKey, file.Size);
        if (!download)
        {
            return TypedResults.Stream(content, file.ContentType, lastModified: file.CreatedAt, enableRangeProcessing: true);
        }

        headers[HeaderNames.ContentSecurityPolicy] = DownloadPolicy;
        return TypedResults.Stream(
            content,
            file.ContentType,
            fileDownloadName: DownloadName(file.FileName, file.ContentType),
            lastModified: file.CreatedAt,
            enableRangeProcessing: true);
    }
}
