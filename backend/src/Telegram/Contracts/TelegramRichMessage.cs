namespace Platform.Telegram.Contracts;

/// <summary>
/// The block markup of a message (<c>RichMessage</c> of the Bot API, ADR-0246) as a tree of blocks. Raw facts in the Bot
/// API's names: what a block becomes in a post is decided by the converter, and a block of a type it does not know is
/// named with a link to the original.
/// </summary>
/// <param name="Blocks">The blocks in their order.</param>
/// <param name="RightToLeft">Whether the message is shown right-to-left.</param>
public sealed record TelegramRichMessage(IReadOnlyList<TelegramRichBlock> Blocks, bool RightToLeft = false);

/// <summary>
/// A block of the markup. Which fields are set depends on <see cref="Type"/>, the Bot API's name of the block:
/// <c>paragraph</c>, <c>heading</c>, <c>pre</c>, <c>footer</c>, <c>divider</c>, <c>mathematical_expression</c>,
/// <c>anchor</c>, <c>list</c>, <c>blockquote</c>, <c>expandable_blockquote</c>, <c>pullquote</c>, <c>collage</c>,
/// <c>slideshow</c>, <c>table</c>, <c>details</c>, <c>map</c>, <c>buttons</c>, <c>photo</c>, <c>video</c>,
/// <c>animation</c>, <c>audio</c>, <c>voice_note</c>, <c>document</c>; new ones may come with nothing else set.
/// </summary>
public sealed record TelegramRichBlock(string Type)
{
    /// <summary>The text of a paragraph, heading, <c>pre</c>, footer or pull quote; the summary of <c>details</c>.</summary>
    public TelegramRichText? Text { get; init; }

    /// <summary>The size of a heading, as Telegram gives it.</summary>
    public int? Size { get; init; }

    /// <summary>The language of a <c>pre</c>.</summary>
    public string? Language { get; init; }

    /// <summary>The source of a formula.</summary>
    public string? Expression { get; init; }

    /// <summary>The blocks inside a quote, collage, slideshow or <c>details</c>.</summary>
    public IReadOnlyList<TelegramRichBlock> Blocks { get; init; } = [];

    /// <summary>The items of a list.</summary>
    public IReadOnlyList<TelegramRichListItem> Items { get; init; } = [];

    /// <summary>The rows of a table.</summary>
    public IReadOnlyList<IReadOnlyList<TelegramRichTableCell>> Rows { get; init; } = [];

    /// <summary>The caption of a file, collage, slideshow or table.</summary>
    public TelegramRichText? Caption { get; init; }

    /// <summary>Whom a quote or a caption credits.</summary>
    public TelegramRichText? Credit { get; init; }

    /// <summary>The file of a photo, video, animation, audio, voice note or document block; a photo is its largest size.</summary>
    public TelegramMedia? Media { get; init; }
}

/// <param name="Label">The marker Telegram shows: <c>•</c>, <c>1.</c>, <c>a)</c>, …</param>
/// <param name="Blocks">The content of the item, a nested list among them.</param>
/// <param name="Numbering">The kind of numbering of an ordered list: <c>1</c>, <c>a</c>, <c>A</c>, <c>i</c> or <c>I</c>.</param>
/// <param name="Checked">For an item with a checkbox: whether it is ticked; <c>null</c> without one.</param>
public sealed record TelegramRichListItem(
    string Label, IReadOnlyList<TelegramRichBlock> Blocks, string? Numbering = null, bool? Checked = null);

/// <param name="Text">The text of the cell; empty for an empty cell.</param>
/// <param name="Header">Whether the cell is a heading.</param>
/// <param name="ColumnSpan">How many columns the cell takes.</param>
public sealed record TelegramRichTableCell(TelegramRichText Text, bool Header = false, int ColumnSpan = 1);

/// <summary>
/// Text of the markup in the same form as a message's: its formatting as entities in UTF-16 units (bold, italic,
/// <c>text_link</c>, <c>code</c>, <c>spoiler</c>, …), so one set of rules reads both.
/// </summary>
public sealed record TelegramRichText(string Text, IReadOnlyList<TelegramTextEntity> Entities)
{
    public static TelegramRichText Empty { get; } = new(string.Empty, []);
}
