using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Platform.Modules.Media.Videos;

/// <summary>
/// The rules of transcoding (E06-06, ADR-0135): which qualities a source gets, the master playlist that lists them,
/// and the files a video folder may hold. The qualities are 360p, 720p and 1080p by the shorter side, so a portrait
/// video gets them too; a source is never enlarged, and one smaller than 360p keeps its own size as its only quality.
/// </summary>
public static partial class VideoLadder
{
    /// <summary>The master playlist: the one address a player opens.</summary>
    public const string MasterFileName = "master.m3u8";

    /// <summary>The rungs, smallest first: the shorter side and the bit rates.</summary>
    public static IReadOnlyList<(int Side, int VideoKbps, int AudioKbps)> Rungs { get; } =
    [
        (360, 800, 96),
        (720, 2800, 128),
        (1080, 5000, 160),
    ];

    /// <summary>The qualities of a source of <paramref name="probe"/>'s size, smallest first; never empty.</summary>
    public static IReadOnlyList<VideoQuality> For(VideoProbe probe)
    {
        ArgumentNullException.ThrowIfNull(probe);
        if (probe.Width <= 0 || probe.Height <= 0)
        {
            throw new ArgumentException("A video has a positive width and height.", nameof(probe));
        }

        var shorter = Math.Min(probe.Width, probe.Height);
        var qualities = Rungs.Where(r => r.Side <= shorter)
            .Select(r => Quality(probe, r.Side, r.VideoKbps, r.AudioKbps))
            .ToList();
        if (qualities.Count == 0)
        {
            var (_, videoKbps, audioKbps) = Rungs[0];
            qualities.Add(Quality(probe, Even(shorter), videoKbps, audioKbps));
        }

        return qualities;
    }

    /// <summary>The HLS master playlist of <paramref name="qualities"/>: each one's bandwidth, size and playlist.</summary>
    public static string MasterPlaylist(IEnumerable<VideoQuality> qualities)
    {
        ArgumentNullException.ThrowIfNull(qualities);
        var playlist = new StringBuilder("#EXTM3U\n#EXT-X-VERSION:3\n");
        foreach (var q in qualities)
        {
            playlist.Append(CultureInfo.InvariantCulture, $"#EXT-X-STREAM-INF:BANDWIDTH={q.Bandwidth},RESOLUTION={q.Width}x{q.Height},NAME=\"{q.Name}\"\n");
            playlist.Append(CultureInfo.InvariantCulture, $"{q.Name}.m3u8\n");
        }

        return playlist.ToString();
    }

    /// <summary>
    /// Whether <paramref name="name"/> can be a file of a video folder: a playlist, a segment or the poster, in lower
    /// case, with no path. Anything else is never read from the storage.
    /// </summary>
    public static bool IsFileName(string? name) => name is { Length: <= 64 } && FileNamePattern().IsMatch(name);

    /// <summary>The MIME type of a video folder's file by its extension.</summary>
    public static string ContentTypeOf(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return Path.GetExtension(name) switch
        {
            ".m3u8" => "application/vnd.apple.mpegurl",
            ".ts" => "video/mp2t",
            ".jpg" => "image/jpeg",
            _ => "application/octet-stream",
        };
    }

    private static VideoQuality Quality(VideoProbe probe, int side, int videoKbps, int audioKbps)
    {
        var shorter = Math.Min(probe.Width, probe.Height);
        var longer = Math.Max(probe.Width, probe.Height);
        var scaledLonger = Math.Max(2, Even((int)Math.Round(longer * (double)side / shorter)));
        var (width, height) = probe.Width >= probe.Height ? (scaledLonger, side) : (side, scaledLonger);
        return new VideoQuality(side.ToString(CultureInfo.InvariantCulture) + "p", width, height, videoKbps, audioKbps);
    }

    private static int Even(int value) => Math.Max(2, value - (value % 2));

    [GeneratedRegex("^[a-z0-9_]+\\.(m3u8|ts|jpg)$", RegexOptions.CultureInvariant)]
    private static partial Regex FileNamePattern();
}
