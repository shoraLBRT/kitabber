namespace Platform.Modules.Comments;

/// <summary>What a comment's attachment is (E09-10, ADR-0139); a GIF is an image.</summary>
public enum CommentAttachmentKind
{
    Image = 1,
    Video = 2,
}

/// <summary>
/// A picture or a video attached to a comment (E09-10, ADR-0139). The file is known only by the identifier the Media
/// module gave it (ADR-0034), checked through <c>IMediaLibrary</c> when the comment is written; its links come with
/// every read. An image keeps its size in pixels, as the browser measured it, so the tree holds its place before it
/// loads (ADR-0040).
/// </summary>
public sealed class CommentAttachment
{
    public Guid CommentId { get; init; }

    /// <summary>The place among the comment's attachments, from 0, in the order the author attached them.</summary>
    public int Position { get; init; }

    public Guid MediaId { get; init; }

    public CommentAttachmentKind Kind { get; init; }

    /// <summary>The picture's width in pixels; <c>null</c> for a video, which is drawn in a 16 : 9 frame.</summary>
    public int? Width { get; init; }

    /// <summary>The picture's height in pixels; <c>null</c> for a video.</summary>
    public int? Height { get; init; }
}
