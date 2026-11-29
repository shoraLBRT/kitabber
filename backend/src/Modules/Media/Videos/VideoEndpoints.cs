using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;
using Platform.Http;
using Platform.Http.Problems;
using Platform.Modules.Media.Storage;
using Platform.Modules.Media.Uploads;

namespace Platform.Modules.Media.Videos;

/// <summary>
/// The videos of the Media module (E06-06, ADR-0135): <c>GET /api/v1/media/{id}/video</c> gives the owner the
/// processing of their video, for a page opened after the upload; <c>GET /api/v1/media/{id}/video/{name}</c> serves
/// the master playlist, the playlists of the qualities, their segments and the poster of a ready video to anyone, as
/// the files of a published post are public. A ready video's folder never changes, so the answers are cached for a year.
/// </summary>
public sealed class VideoEndpoints : IApiEndpoints
{
    public void MapV1(IEndpointRouteBuilder v1)
    {
        v1.MapGet("/media/{id:guid}/video", StateAsync)
            .WithTags("Media")
            .RequireAuthorization()
            .Produces<VideoState>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetVideoProcessing")
            .WithSummary("The processing of the caller's uploaded video: status, progress, qualities and playlist");
        v1.MapGet("/media/{id:guid}/video/{name}", FileAsync)
            .WithTags("Media")
            .AllowAnonymous()
            .Produces(StatusCodes.Status200OK, contentType: "application/vnd.apple.mpegurl")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetVideoFile")
            .WithSummary("A file of a ready video: the HLS master playlist, a quality's playlist, a segment or the poster");
    }

    private static async Task<IResult> StateAsync(Guid id, ClaimsPrincipal user, MediaDbContext db, CancellationToken ct)
    {
        if (UploadEndpoints.AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        // Someone else's video is not found, as if it did not exist: its existence is not the caller's to learn.
        var video = await db.Videos.AsNoTracking().SingleOrDefaultAsync(v => v.FileId == id && v.OwnerAccountId == account, ct);
        return video is null ? ApiProblems.NotFound() : TypedResults.Ok(VideoState.Of(video));
    }

    private static async Task<IResult> FileAsync(
        Guid id, string name, HttpContext http, MediaDbContext db, IObjectStorage storage, CancellationToken ct)
    {
        if (!VideoLadder.IsFileName(name))
        {
            return ApiProblems.NotFound();
        }

        var folder = await db.Videos.AsNoTracking()
            .Where(v => v.FileId == id && v.Status == VideoStatus.Ready)
            .Select(v => v.OutputKey)
            .SingleOrDefaultAsync(ct);
        if (folder is null || await storage.OpenReadAsync(folder + "/" + name, ct) is not { } content)
        {
            return ApiProblems.NotFound();
        }

        http.Response.Headers[HeaderNames.CacheControl] = "public, max-age=31536000, immutable";
        return TypedResults.Stream(content, VideoLadder.ContentTypeOf(name));
    }
}
