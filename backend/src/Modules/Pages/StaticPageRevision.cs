namespace Platform.Modules.Pages;

/// <summary>
/// One saved edit of a static page (ADR-0178). The revisions of a page are numbered from 1; the highest number is what
/// the page shows, the rest are its history. A revision is never changed: going back to an old text saves it again.
/// </summary>
public sealed class StaticPageRevision
{
    /// <summary>The longest title.</summary>
    public const int TitleMaxLength = 120;

    /// <summary>The longest text, in characters.</summary>
    public const int BodyMaxLength = 50_000;

    public required string Slug { get; init; }

    public required int Number { get; init; }

    public required string Title { get; init; }

    /// <summary>The text: paragraphs split by an empty line, <c>## </c> starts a heading, <c>- </c> an item of a list.</summary>
    public required string Body { get; init; }

    public required DateTimeOffset EditedAt { get; init; }

    /// <summary>The account of the administrator who saved it.</summary>
    public required Guid EditedBy { get; init; }
}
