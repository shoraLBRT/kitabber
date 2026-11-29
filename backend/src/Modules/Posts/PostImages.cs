using System.Text.Json.Nodes;
using Platform.Modules.Media.Contracts;

namespace Platform.Modules.Posts;

/// <summary>
/// The pictures of a post's image blocks (E05-06, ADR-0049). A block names an uploaded file by its id; the post may
/// only show images its author uploaded, and the reader gets their signed sources next to the document, because the
/// document itself stores no links.
/// </summary>
public static class PostImages
{
    public const string NotYoursMessage = "Такого изображения нет среди ваших загрузок.";

    public const string NotYourVideoMessage = "Такого видео нет среди ваших загрузок.";

    /// <summary>
    /// The widths offered for a picture of a post (ADR-0040): the text column is at most 680 CSS pixels wide, so 1920
    /// covers it at density 3 and 320 a narrow phone at density 1.
    /// </summary>
    public static readonly IReadOnlyList<ImageVariant> Variants =
    [
        ImageVariant.ToWidth(320, ImageFormat.WebP),
        ImageVariant.ToWidth(640, ImageFormat.WebP),
        ImageVariant.ToWidth(960, ImageFormat.WebP),
        ImageVariant.ToWidth(1280, ImageFormat.WebP),
        ImageVariant.ToWidth(1920, ImageFormat.WebP),
    ];

    /// <summary>
    /// The files the image and gallery blocks (E05-12, ADR-0133) and the pictures of link cards (E05-13, ADR-0144) of a
    /// cleaned document name, in reading order, each with the path of its field in the post input:
    /// <c>body.blocks[i].data.media</c>, <c>body.blocks[i].data.items[j].media</c> or <c>body.blocks[i].data.image</c>.
    /// </summary>
    public static IEnumerable<(string Path, Guid MediaId)> MediaIds(JsonObject document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document["blocks"] is not JsonArray blocks)
        {
            yield break;
        }

        for (var i = 0; i < blocks.Count; i++)
        {
            if (blocks[i] is not JsonObject block)
            {
                continue;
            }

            var type = block["type"]?.GetValue<string>();
            if (type == "image" && MediaOf(block["data"]) is { } id)
            {
                yield return ($"body.blocks[{i}].data.media", id);
            }
            else if (type == "link" && block["data"]?["image"]?.GetValue<string>() is { } image
                && Guid.TryParse(image, out var cardImage))
            {
                // The picture the server copied for a link card (E05-13, ADR-0144), an upload of the author.
                yield return ($"body.blocks[{i}].data.image", cardImage);
            }
            else if (type == "gallery" && block["data"]?["items"] is JsonArray items)
            {
                for (var j = 0; j < items.Count; j++)
                {
                    if (MediaOf(items[j]) is { } itemId)
                    {
                        yield return ($"body.blocks[{i}].data.items[{j}].media", itemId);
                    }
                }
            }
        }
    }

    /// <summary>
    /// The files the video blocks (E06-14, ADR-0136) of a cleaned document name, in reading order, each with the path of
    /// its field in the post input: <c>body.blocks[i].data.media</c>.
    /// </summary>
    public static IEnumerable<(string Path, Guid MediaId)> VideoIds(JsonObject document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document["blocks"] is not JsonArray blocks)
        {
            yield break;
        }

        for (var i = 0; i < blocks.Count; i++)
        {
            if (blocks[i] is JsonObject block && block["type"]?.GetValue<string>() == "video"
                && MediaOf(block["data"]) is { } id)
            {
                yield return ($"body.blocks[{i}].data.media", id);
            }
        }
    }

    private static Guid? MediaOf(JsonNode? picture) =>
        picture?["media"]?.GetValue<string>() is { } value && Guid.TryParse(value, out var id) ? id : null;

    /// <summary>
    /// The pictures that name a file which is not an image uploaded by <paramref name="accountId"/> and the video blocks
    /// that name a file which is not a video uploaded by them (<see cref="VideoIds"/>), by the path of the field; empty
    /// when every file is the author's own and of the block's kind. A video still processing, or one whose processing
    /// failed, is the author's own all the same (ADR-0136): the post page shows its poster once it is ready.
    /// </summary>
    public static async Task<Dictionary<string, string[]>> ProblemsAsync(
        JsonObject document, Guid accountId, IMediaLibrary media, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(media);
        var problems = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var files = new Dictionary<Guid, MediaFileSummary?>();
        var named = MediaIds(document)
            .Select(m => (m.Path, m.MediaId, Kind: MediaFileKind.Image, Message: NotYoursMessage))
            .Concat(VideoIds(document)
                .Select(m => (m.Path, m.MediaId, Kind: MediaFileKind.Video, Message: NotYourVideoMessage)));
        foreach (var (path, id, kind, message) in named)
        {
            if (!files.TryGetValue(id, out var file))
            {
                file = await media.FindAsync(id, cancellationToken);
                files[id] = file;
            }

            if (file is null || file.Kind != kind || file.OwnerAccountId != accountId)
            {
                problems[path] = [message];
            }
        }

        return problems;
    }

    /// <summary>The previews of every picture in <paramref name="bodies"/> (ADR-0067), one query for all of them, keyed by file id.</summary>
    public static async Task<IReadOnlyDictionary<Guid, ImagePreview>> PreviewsAsync(
        IEnumerable<JsonObject> bodies, IMediaLibrary media, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(media);
        var ids = bodies.SelectMany(b => MediaIds(b).Select(m => m.MediaId)).ToHashSet();
        return ids.Count == 0
            ? new Dictionary<Guid, ImagePreview>()
            : await media.ImagePreviewsAsync(ids, cancellationToken);
    }

    /// <summary>The sources of every picture in <paramref name="bodies"/>, one query for all of them, keyed by file id.</summary>
    public static async Task<IReadOnlyDictionary<Guid, IReadOnlyList<ImageSource>>> SourcesAsync(
        IEnumerable<JsonObject> bodies, IMediaLibrary media, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(media);
        var ids = bodies.SelectMany(b => MediaIds(b).Select(m => m.MediaId)).ToHashSet();
        return ids.Count == 0
            ? new Dictionary<Guid, IReadOnlyList<ImageSource>>()
            : await media.ImageSourcesAsync(ids, Variants, cancellationToken);
    }
}
