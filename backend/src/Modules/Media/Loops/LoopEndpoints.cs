using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;
using Platform.Http;
using Platform.Http.Problems;
using Platform.Modules.Media.ImageChecks;
using Platform.Modules.Media.Storage;

namespace Platform.Modules.Media.Loops;

/// <summary>
/// The looping videos of animated GIFs (E06-08, ADR-0164): <c>GET /api/v1/media/{id}/loop/{name}</c> serves
/// <c>loop.mp4</c> or <c>loop.webm</c> of a ready loop to anyone, as the GIF itself is public, in byte ranges (Safari
/// plays an MP4 only so) and cached for a year: a ready loop's folder never changes.
/// </summary>
public sealed class LoopEndpoints : IApiEndpoints
{
    public void MapV1(IEndpointRouteBuilder v1)
    {
        v1.MapGet("/media/{id:guid}/loop/{name}", FileAsync)
            .WithTags("Media")
            .AllowAnonymous()
            .Produces(StatusCodes.Status200OK, contentType: "video/mp4")
            .Produces(StatusCodes.Status206PartialContent, contentType: "video/mp4")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetGifLoopFile")
            .WithSummary("The looping video of an animated GIF: loop.mp4 (H.264) or loop.webm (VP9), muted");
    }

    /// <summary>The API path of a file of a loop (<see cref="GifVideoJob.Mp4FileName"/> or <see cref="GifVideoJob.WebmFileName"/>).</summary>
    public static string FileUrl(Guid mediaId, string name) =>
        string.Create(CultureInfo.InvariantCulture, $"/api/v1/media/{mediaId}/loop/{name}");

    private static async Task<IResult> FileAsync(
        Guid id, string name, HttpContext http, MediaDbContext db, IObjectStorage storage, CancellationToken ct)
    {
        if (!GifVideoJob.IsFileName(name))
        {
            return ApiProblems.NotFound();
        }

        var loop = await db.Loops.AsNoTracking()
            .Where(l => l.FileId == id && l.Status == LoopStatus.Ready)
            // The loop of an image held or rejected after the check for explicit content (ADR-0187) is not served.
            .Where(l => !db.Files.Any(f => f.Id == l.FileId && (f.IsPrivate || f.ImageCheck == ImageCheckStatus.Held || f.ImageCheck == ImageCheckStatus.Rejected)))
            .Select(l => new { l.OutputKey, l.Mp4Size, l.WebmSize, l.UpdatedAt })
            .SingleOrDefaultAsync(ct);
        var size = name == GifVideoJob.WebmFileName ? loop?.WebmSize : loop?.Mp4Size;
        if (loop?.OutputKey is null || size is not { } length)
        {
            return ApiProblems.NotFound();
        }

        var headers = http.Response.Headers;
        headers[HeaderNames.CacheControl] = "public, max-age=31536000, immutable";
        headers[HeaderNames.XContentTypeOptions] = "nosniff";
        var content = new StoredObjectStream(storage, loop.OutputKey + "/" + name, length);
        return TypedResults.Stream(
            content, GifVideoJob.ContentTypeOf(name), lastModified: loop.UpdatedAt, enableRangeProcessing: true);
    }
}
