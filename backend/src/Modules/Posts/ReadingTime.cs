using System.Text.Json.Nodes;

namespace Platform.Modules.Posts;

/// <summary>
/// How long a post takes to read (E07-15, ADR-0154), counted from the body on every read: the words of
/// <see cref="PostText"/> at <see cref="WordsPerMinute"/> and <see cref="SecondsPerPicture"/> for every picture, video
/// and embed (a gallery counts each of its pictures), rounded to whole minutes. A post under half a minute reads in 0
/// minutes, and the page and the feed card show no time for it.
/// </summary>
public static class ReadingTime
{
    public const int WordsPerMinute = 200;
    public const int SecondsPerPicture = 12;

    private static readonly char[] _spaces = [' ', '\n', '\t', '\r', ' '];

    /// <param name="body">The parsed block document; <c>null</c> reads in 0 minutes.</param>
    public static int Minutes(JsonObject? body)
    {
        var words = PostText.Of(body).Split(_spaces, StringSplitOptions.RemoveEmptyEntries).Length;
        var seconds = (words * 60.0 / WordsPerMinute) + (Pictures(body) * SecondsPerPicture);
        return (int)Math.Round(seconds / 60, MidpointRounding.AwayFromZero);
    }

    private static int Pictures(JsonObject? body) =>
        body?["blocks"] is JsonArray blocks
            ? blocks.OfType<JsonObject>().Sum(block => block["type"] is JsonValue value
                && value.TryGetValue<string>(out var type)
                    ? type switch
                    {
                        "image" or "video" or "embed" => 1,
                        "gallery" => (block["data"]?["items"] as JsonArray)?.Count ?? 0,
                        _ => 0,
                    }
                    : 0)
            : 0;
}
