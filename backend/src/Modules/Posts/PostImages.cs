using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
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

    public const string NotYourAudioMessage = "Такого аудио нет среди ваших загрузок.";

    public const string NotYourFileMessage = "Такого файла нет среди ваших загрузок.";

    public const string FileMismatchMessage = "Имя и размер файла должны быть такими, как при загрузке.";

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

    public const string NotYourCoverMessage = "Обложка — одно из ваших загруженных изображений.";

    /// <summary>
    /// The widths of a post's cover on its feed card (E05-24, ADR-0150): cut around the centre to the proportions of a
    /// link preview, 1.91 : 1, so the card reserves its box before a byte arrives and the cover reads the same there and
    /// in the preview of a link.
    /// </summary>
    public static readonly IReadOnlyList<ImageVariant> CoverVariants =
    [
        new(640, 336, ImageFormat.WebP),
        new(960, 504, ImageFormat.WebP),
        new(1280, 672, ImageFormat.WebP),
        new(1920, 1008, ImageFormat.WebP),
    ];

    /// <summary>
    /// The cover as the preview of a link to the post gives it (Open Graph, E05-24, ADR-0150): 1200 by 630 pixels in
    /// JPEG, the size and the format every link preview reads.
    /// </summary>
    public static readonly ImageVariant OpenGraphVariant = new(1200, 630, ImageFormat.Jpeg);

    /// <summary>
    /// The files the image and gallery blocks (E05-12, ADR-0133) and the pictures of link cards (E05-13, ADR-0144) and the
    /// photos of person cards (E05-19, ADR-0159) of a cleaned document name, in reading order, each with the path of its
    /// field in the post input: <c>body.blocks[i].data.media</c>, <c>body.blocks[i].data.items[j].media</c>,
    /// <c>body.blocks[i].data.image</c> or <c>body.blocks[i].data.photo</c>.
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
            else if (type == "person" && block["data"]?["photo"]?.GetValue<string>() is { } photo
                && Guid.TryParse(photo, out var personPhoto))
            {
                // The photo of a person's card (E05-19, ADR-0159), an upload of the author.
                yield return ($"body.blocks[{i}].data.photo", personPhoto);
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

    /// <summary>
    /// The files the audio and file blocks (E05-18, ADR-0158) of a cleaned document name, in reading order, each with
    /// the path of its field in the post input, the kind the block needs and the block's data.
    /// </summary>
    public static IEnumerable<(string Path, Guid MediaId, MediaFileKind Kind, JsonNode? Data)> AttachmentIds(JsonObject document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document["blocks"] is not JsonArray blocks)
        {
            yield break;
        }

        for (var i = 0; i < blocks.Count; i++)
        {
            if (blocks[i] is not JsonObject block || MediaOf(block["data"]) is not { } id)
            {
                continue;
            }

            var type = block["type"]?.GetValue<string>();
            if (type is "audio" or "file")
            {
                var kind = type == "audio" ? MediaFileKind.Audio : MediaFileKind.File;
                yield return ($"body.blocks[{i}].data.media", id, kind, block["data"]);
            }
        }
    }

    /// <summary>Every uploaded file a cleaned document names: pictures, videos, audio and files.</summary>
    public static IEnumerable<Guid> AllIds(JsonObject document) =>
        MediaIds(document).Select(m => m.MediaId)
            .Concat(VideoIds(document).Select(m => m.MediaId))
            .Concat(AttachmentIds(document).Select(m => m.MediaId));

    private static Guid? MediaOf(JsonNode? picture) =>
        picture?["media"]?.GetValue<string>() is { } value && Guid.TryParse(value, out var id) ? id : null;

    /// <summary>
    /// The pictures that name a file which is not an image uploaded by <paramref name="accountId"/> and the video blocks
    /// that name a file which is not a video uploaded by them (<see cref="VideoIds"/>), by the path of the field; empty
    /// when every file is the author's own and of the block's kind. A video still processing, or one whose processing
    /// failed, is the author's own all the same (ADR-0136): the post page shows its poster once it is ready.
    /// A file of someone else is let through only when it is among <paramref name="alreadyThere"/>, the files the post has
    /// or had before this edit (E07-13, ADR-0232): the author and the co-author keep each other's files, and neither adds a
    /// stranger's. It is read only when such a file is met.
    /// </summary>
    public static async Task<Dictionary<string, string[]>> ProblemsAsync(
        JsonObject document,
        Guid accountId,
        IMediaLibrary media,
        CancellationToken cancellationToken,
        Func<CancellationToken, Task<IReadOnlySet<Guid>>>? alreadyThere = null)
    {
        IReadOnlySet<Guid>? there = null;
        ArgumentNullException.ThrowIfNull(media);
        var problems = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var files = new Dictionary<Guid, MediaFileSummary?>();
        var named = MediaIds(document)
            .Select(m => (m.Path, m.MediaId, Kind: MediaFileKind.Image, Message: NotYoursMessage))
            .Concat(VideoIds(document)
                .Select(m => (m.Path, m.MediaId, Kind: MediaFileKind.Video, Message: NotYourVideoMessage)))
            .Concat(AttachmentIds(document)
                .Select(m => (m.Path, m.MediaId, m.Kind, Message: m.Kind == MediaFileKind.Audio ? NotYourAudioMessage : NotYourFileMessage)));
        foreach (var (path, id, kind, message) in named)
        {
            if (!files.TryGetValue(id, out var file))
            {
                file = await media.FindAsync(id, cancellationToken);
                files[id] = file;
            }

            if (file is null || file.Kind != kind)
            {
                problems[path] = [message];
            }
            else if (file.OwnerAccountId != accountId)
            {
                there ??= alreadyThere is null ? new HashSet<Guid>() : await alreadyThere(cancellationToken);
                if (!there.Contains(id))
                {
                    problems[path] = [message];
                }
            }
        }

        // A file block shows the name and the size of the upload, never others (ADR-0158): what the reader is offered
        // is what the download gives.
        foreach (var (path, id, kind, data) in AttachmentIds(document))
        {
            if (kind == MediaFileKind.File && files[id] is { } file && !problems.ContainsKey(path)
                && (data?["size"]?.GetValue<long>() != file.Size
                    || data?["name"]?.GetValue<string>() != ShownName(file.FileName)))
            {
                problems[path[..^"media".Length] + "name"] = [FileMismatchMessage];
            }
        }

        return problems;
    }

    /// <summary>
    /// The name of an upload as the file block keeps it (ADR-0158): runs of white space and control characters made
    /// single spaces and the ends trimmed, as every plain text field of a block; empty without a name.
    /// </summary>
    public static string ShownName(string? fileName) =>
        Regex.Replace(fileName ?? string.Empty, @"[\s\p{Cc}]+", " ").Trim();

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

    /// <summary>
    /// The covers <paramref name="mediaIds"/> name (E05-24, ADR-0150), keyed by file id, read at once for a page of a
    /// feed: the card's sources, the preview and the Open Graph link. A file that is no longer an image has no entry.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, PostCoverView>> CoversAsync(
        IEnumerable<Guid> mediaIds, IMediaLibrary media, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(media);
        var ids = mediaIds.ToHashSet();
        if (ids.Count == 0)
        {
            return new Dictionary<Guid, PostCoverView>();
        }

        var sources = await media.ImageSourcesAsync(ids, CoverVariants, cancellationToken);
        var shared = await media.ImageUrlsAsync(ids, OpenGraphVariant, cancellationToken);
        var previews = await media.ImagePreviewsAsync(ids, cancellationToken);
        return ids
            .Where(id => sources.ContainsKey(id) && shared.ContainsKey(id))
            .ToDictionary(id => id, id => new PostCoverView(id, sources[id], previews.GetValueOrDefault(id), shared[id]));
    }

    /// <summary>
    /// The looping videos of the animated GIFs in <paramref name="bodies"/> (E06-08, ADR-0164), one query for all of
    /// them, keyed by file id.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, ImageLoop>> LoopsAsync(
        IEnumerable<JsonObject> bodies, IMediaLibrary media, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(media);
        var ids = bodies.SelectMany(b => MediaIds(b).Select(m => m.MediaId)).ToHashSet();
        return ids.Count == 0
            ? new Dictionary<Guid, ImageLoop>()
            : await media.ImageLoopsAsync(ids, cancellationToken);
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
