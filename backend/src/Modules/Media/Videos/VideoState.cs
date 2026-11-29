using System.Globalization;

namespace Platform.Modules.Media.Videos;

/// <summary>
/// The processing of a video as the API and the realtime event <c>media.video</c> show it (E06-06, ADR-0135).
/// </summary>
/// <param name="MediaId">The video's media file.</param>
/// <param name="Status"><c>pending</c>, <c>processing</c>, <c>ready</c> or <c>failed</c>.</param>
/// <param name="Progress">From 0 to 100; 100 only once ready.</param>
/// <param name="Failure">
/// Why it failed: <c>video_unreadable</c>, <c>video_too_long</c> or <c>video_processing_failed</c>; <c>null</c> otherwise.
/// </param>
/// <param name="Width">The width as shown, once known.</param>
/// <param name="Height">The height as shown, once known.</param>
/// <param name="DurationSeconds">The duration in seconds, once known.</param>
/// <param name="Qualities">The qualities made, smallest first, such as <c>360p</c>; empty until ready.</param>
/// <param name="PlaylistUrl">The HLS master playlist once ready, a path of this API; otherwise <c>null</c>.</param>
/// <param name="PosterUrl">The poster once ready, a path of this API; otherwise <c>null</c>.</param>
public sealed record VideoState(
    Guid MediaId,
    string Status,
    int Progress,
    string? Failure,
    int? Width,
    int? Height,
    double? DurationSeconds,
    IReadOnlyList<string> Qualities,
    string? PlaylistUrl,
    string? PosterUrl)
{
    /// <summary>The state of <paramref name="video"/>.</summary>
    public static VideoState Of(MediaVideo video)
    {
        ArgumentNullException.ThrowIfNull(video);
        var ready = video.Status == VideoStatus.Ready;
        return new VideoState(
            video.FileId,
            video.Status.ToString().ToLowerInvariant(),
            video.Progress,
            video.Failure,
            video.Width,
            video.Height,
            video.DurationMs is { } ms ? Math.Round(ms / 1000.0, 3) : null,
            ready ? [.. video.Qualities] : [],
            ready ? FileUrl(video.FileId, VideoLadder.MasterFileName) : null,
            ready ? FileUrl(video.FileId, VideoJob.PosterFileName) : null);
    }

    /// <summary>The API path of a file of the video folder (<see cref="VideoEndpoints"/>).</summary>
    public static string FileUrl(Guid mediaId, string name) =>
        string.Create(CultureInfo.InvariantCulture, $"/api/v1/media/{mediaId}/video/{name}");
}
