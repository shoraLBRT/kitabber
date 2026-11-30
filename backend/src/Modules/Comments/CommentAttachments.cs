using Microsoft.EntityFrameworkCore;
using Platform.Modules.Media.Contracts;

namespace Platform.Modules.Comments;

/// <summary>An attachment of a new comment (E09-10, ADR-0139).</summary>
/// <param name="Media">The uploaded file, as <c>POST /api/v1/media</c> returned it: an image (a GIF too) or a video.</param>
/// <param name="Width">The picture's width in pixels, from 1 to 20000; required for an image, ignored for a video.</param>
/// <param name="Height">The picture's height in pixels, from 1 to 20000; required for an image, ignored for a video.</param>
public sealed record CommentAttachmentInput(Guid Media, int? Width = null, int? Height = null);

/// <summary>An attachment of a comment as the page draws it (E09-10, ADR-0139).</summary>
/// <param name="Media">The file: the page builds a video's poster and playlist addresses from it (ADR-0135).</param>
/// <param name="Kind"><c>image</c> (a GIF too) or <c>video</c>.</param>
/// <param name="Width">The picture's width in pixels; <c>null</c> for a video.</param>
/// <param name="Height">The picture's height in pixels; <c>null</c> for a video.</param>
/// <param name="Sources">The signed sources of a picture, narrowest first (ADR-0040); empty for a video.</param>
/// <param name="Preview">What stands in place of a picture until it loads (ADR-0067); <c>null</c> for a video.</param>
/// <param name="Loop">The looping video of an animated GIF (E06-08, ADR-0164); <c>null</c> without a ready one and for a video.</param>
public sealed record CommentAttachmentView(
    Guid Media,
    string Kind,
    int? Width,
    int? Height,
    IReadOnlyList<ImageSource> Sources,
    ImagePreview? Preview,
    ImageLoop? Loop = null);

/// <summary>
/// The limits and the checks of a comment's attachments (E09-10, ADR-0139): up to <see cref="MaxImages"/> images or one
/// video, never both, each the author's own upload of that kind, checked through the Media module's contract.
/// </summary>
public static class CommentAttachments
{
    /// <summary>The most pictures a comment takes.</summary>
    public const int MaxImages = 4;

    /// <summary>The most videos a comment takes; a comment with a video takes no pictures.</summary>
    public const int MaxVideos = 1;

    /// <summary>The longest side of a picture the server takes as a size.</summary>
    public const int MaxSide = 20_000;

    public const string NotYoursMessage = "Такого изображения или видео нет среди ваших загрузок.";

    public static readonly string CountMessage =
        $"К комментарию — до {MaxImages} изображений или одно видео.";

    public const string SizeMessage = "Укажите размер изображения.";

    public const string RepeatedMessage = "Этот файл уже прикреплён.";

    /// <summary>
    /// The widths offered for a comment's picture: a thumbnail in the tree is at most 320 CSS pixels wide, the viewer
    /// fills the screen (ADR-0134).
    /// </summary>
    public static readonly IReadOnlyList<ImageVariant> Variants =
    [
        ImageVariant.ToWidth(320, ImageFormat.WebP),
        ImageVariant.ToWidth(640, ImageFormat.WebP),
        ImageVariant.ToWidth(1280, ImageFormat.WebP),
        ImageVariant.ToWidth(1920, ImageFormat.WebP),
    ];

    /// <summary>
    /// Why <paramref name="inputs"/> cannot be attached by <paramref name="accountId"/>, by the path of the field
    /// (<c>attachments</c>, <c>attachments[i].media</c>, <c>attachments[i].width</c>), with the attachments to keep
    /// when there is no problem: every file must be the author's own image or video (one still processing too,
    /// ADR-0136), each once, at most <see cref="MaxImages"/> images or <see cref="MaxVideos"/> video and not both.
    /// </summary>
    public static async Task<(Dictionary<string, string[]> Problems, List<(CommentAttachmentInput Input, CommentAttachmentKind Kind)> Kept)>
        CheckAsync(
            IReadOnlyList<CommentAttachmentInput> inputs,
            Guid accountId,
            IMediaLibrary media,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(media);
        var problems = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var kept = new List<(CommentAttachmentInput, CommentAttachmentKind)>();
        if (inputs.Count > MaxImages)
        {
            problems["attachments"] = [CountMessage];
            return (problems, kept);
        }

        var seen = new HashSet<Guid>();
        for (var i = 0; i < inputs.Count; i++)
        {
            var input = inputs[i];
            if (input is null || !seen.Add(input.Media))
            {
                problems[$"attachments[{i}].media"] = [RepeatedMessage];
                continue;
            }

            var file = await media.FindAsync(input.Media, cancellationToken);
            CommentAttachmentKind? kind = file?.Kind switch
            {
                MediaFileKind.Image => CommentAttachmentKind.Image,
                MediaFileKind.Video => CommentAttachmentKind.Video,
                _ => null,
            };
            if (file is null || kind is null || file.OwnerAccountId != accountId)
            {
                problems[$"attachments[{i}].media"] = [NotYoursMessage];
                continue;
            }

            if (kind == CommentAttachmentKind.Image && !SizeIsValid(input))
            {
                problems[$"attachments[{i}].width"] = [SizeMessage];
                continue;
            }

            kept.Add((input, kind.Value));
        }

        if (problems.Count == 0 && CountProblem(kept.Select(k => k.Item2)) is { } count)
        {
            problems["attachments"] = [count];
        }

        return (problems, kept);
    }

    /// <summary>
    /// Why a comment may not take attachments of <paramref name="kinds"/>, or <c>null</c> when it may: at most
    /// <see cref="MaxImages"/> images, or one video and nothing else.
    /// </summary>
    public static string? CountProblem(IEnumerable<CommentAttachmentKind> kinds)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        var list = kinds.ToList();
        var videos = list.Count(k => k == CommentAttachmentKind.Video);
        return list.Count > MaxImages || videos > MaxVideos || (videos > 0 && list.Count > videos) ? CountMessage : null;
    }

    private static bool SizeIsValid(CommentAttachmentInput input) =>
        input.Width is >= 1 and <= MaxSide && input.Height is >= 1 and <= MaxSide;

    /// <summary>The rows of the attachments kept for <paramref name="commentId"/>, in their order.</summary>
    public static IEnumerable<CommentAttachment> Rows(
        Guid commentId, IEnumerable<(CommentAttachmentInput Input, CommentAttachmentKind Kind)> kept) =>
        kept.Select((k, i) => new CommentAttachment
        {
            CommentId = commentId,
            Position = i,
            MediaId = k.Input.Media,
            Kind = k.Kind,
            Width = k.Kind == CommentAttachmentKind.Image ? k.Input.Width : null,
            Height = k.Kind == CommentAttachmentKind.Image ? k.Input.Height : null,
        });

    /// <summary>
    /// The attachments of the shown comments among <paramref name="commentIds"/>, by comment, with the sources and the
    /// previews of their pictures: one query for the rows and one each for the sources and the previews.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, IReadOnlyList<CommentAttachmentView>>> ViewsAsync(
        CommentsDbContext db,
        IMediaLibrary media,
        IReadOnlyCollection<Guid> commentIds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(media);
        if (commentIds.Count == 0)
        {
            return new Dictionary<Guid, IReadOnlyList<CommentAttachmentView>>();
        }

        var rows = await db.Attachments.AsNoTracking()
            .Where(a => commentIds.Contains(a.CommentId))
            .ToListAsync(cancellationToken);
        return await ViewsAsync(rows, media, cancellationToken);
    }

    /// <summary>The views of <paramref name="rows"/>, by comment, in their order.</summary>
    public static async Task<IReadOnlyDictionary<Guid, IReadOnlyList<CommentAttachmentView>>> ViewsAsync(
        IReadOnlyCollection<CommentAttachment> rows, IMediaLibrary media, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(media);
        if (rows.Count == 0)
        {
            return new Dictionary<Guid, IReadOnlyList<CommentAttachmentView>>();
        }

        var images = rows.Where(a => a.Kind == CommentAttachmentKind.Image).Select(a => a.MediaId).ToHashSet();
        var sources = images.Count == 0
            ? new Dictionary<Guid, IReadOnlyList<ImageSource>>()
            : await media.ImageSourcesAsync(images, Variants, cancellationToken);
        var previews = images.Count == 0
            ? new Dictionary<Guid, ImagePreview>()
            : await media.ImagePreviewsAsync(images, cancellationToken);
        var loops = images.Count == 0
            ? new Dictionary<Guid, ImageLoop>()
            : await media.ImageLoopsAsync(images, cancellationToken);
        return rows
            .GroupBy(a => a.CommentId)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyList<CommentAttachmentView>)[
                    .. g.OrderBy(a => a.Position).Select(a => View(a, sources, previews, loops))]);
    }

    private static CommentAttachmentView View(
        CommentAttachment attachment,
        IReadOnlyDictionary<Guid, IReadOnlyList<ImageSource>> sources,
        IReadOnlyDictionary<Guid, ImagePreview> previews,
        IReadOnlyDictionary<Guid, ImageLoop> loops) =>
        attachment.Kind == CommentAttachmentKind.Image
            ? new CommentAttachmentView(
                attachment.MediaId,
                "image",
                attachment.Width,
                attachment.Height,
                sources.TryGetValue(attachment.MediaId, out var found) ? found : [],
                previews.GetValueOrDefault(attachment.MediaId),
                loops.GetValueOrDefault(attachment.MediaId))
            : new CommentAttachmentView(attachment.MediaId, "video", null, null, [], null);
}
