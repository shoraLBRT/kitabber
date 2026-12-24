using System.Text.Json.Nodes;
using Platform.Modules.Editor.Contracts;

namespace Platform.Modules.Editor.Blocks;

/// <summary>
/// Every released version of the block schemas (ADR-0023). A new block type is added to the current version; a change
/// to an existing block that a stored document would fail or read differently is a new version, added here next to
/// the old ones.
/// </summary>
public static class BlockSchemas
{
    public const string Paragraph = "paragraph";
    public const string Header = "header";
    public const string List = "list";
    public const string Quote = "quote";
    public const string Delimiter = "delimiter";
    public const string Image = "image";
    public const string Gallery = "gallery";
    public const string Video = "video";

    /// <summary>
    /// An uploaded audio file with a caption (E05-18, ADR-0158), played by the page's own player; and an attached file
    /// (a PDF of the article, an archive), shown with its name, size and type and downloaded under its name.
    /// </summary>
    public const string Audio = "audio";

    public const string File = "file";

    /// <summary>The longest name of an attached file the block shows, in characters: the longest name the media service keeps.</summary>
    public const int FileNameMaxLength = 255;
    public const string Embed = "embed";
    public const string Link = "link";
    public const string Code = "code";
    public const string Poll = "poll";

    /// <summary>
    /// A callout, a warning and a spoiler (E05-17, ADR-0147): one text in inline HTML, cleaned as a paragraph's, in a
    /// box of its kind. The reader opens a spoiler by a click; the document keeps its text as any other.
    /// </summary>
    public const string Callout = "callout";

    public const string Warning = "warning";

    public const string Spoiler = "spoiler";
    public const string Formula = "formula";

    /// <summary>
    /// The list of footnotes and sources (E05-27, ADR-0152): one block at the end of the document with the entries the
    /// markers of the text point to (<see cref="Blocks.Footnotes"/>).
    /// </summary>
    public const string Footnotes = "footnotes";

    /// <summary>
    /// A table (E05-28, ADR-0153): rows of cells in inline HTML, cleaned as a paragraph's text, the first row a heading
    /// row when <c>withHeadings</c> is set.
    /// </summary>
    public const string Table = "table";

    /// <summary>
    /// The most columns and rows of a table (ADR-0153): 20 columns are already a wide sheet to scroll on a phone; 200
    /// rows a long reference table, while a post stays a text and not a spreadsheet.
    /// </summary>
    public const int TableMaxColumns = 20;

    /// <summary>
    /// A person's card (E05-19, ADR-0159): an optional photo (an upload of the author), the name in plain text and a
    /// caption in inline HTML, cleaned as an image's caption.
    /// </summary>
    public const string Person = "person";

    /// <summary>The longest name on a person's card, in characters (ADR-0159): a full name with a title, two lines on a phone.</summary>
    public const int PersonNameMaxLength = 100;

    /// <summary>
    /// A big number with a caption (E05-19, ADR-0159): the value in plain text («42 %», «1,3 млн», «×10») and a caption
    /// in inline HTML, cleaned as an image's caption.
    /// </summary>
    public const string Number = "number";

    /// <summary>The longest value of a number block, in characters (ADR-0159): one line in large type on a phone.</summary>
    public const int NumberValueMaxLength = 24;

    /// <summary>
    /// A card of another post of the platform (E05-20, ADR-0160): only the post's id is stored; the Posts module draws
    /// the card as the post is now, for each reader.
    /// </summary>
    public const string EmbeddedPost = "embeddedPost";

    public const int TableMaxRows = 200;

    /// <summary>
    /// The longest text of all the cells of a table together, in characters a reader sees (ADR-0153): 20 000, as the
    /// longest code block.
    /// </summary>
    public const int TableMaxTextLength = 20_000;

    /// <summary>
    /// The longest LaTeX source of a formula block, in characters (E05-26, ADR-0151): 2000, a long system of equations,
    /// while one formula stays one formula. A document holds a bounded number of them (<see cref="FormulaBlocks"/>).
    /// </summary>
    public const int FormulaMaxLength = 2000;

    /// <summary>
    /// The fewest and the most options of a poll (E05-16, ADR-0146): two make a choice; ten keep it one glance on a
    /// phone, as in Telegram.
    /// </summary>
    public const int PollMinOptions = 2;

    public const int PollMaxOptions = 10;

    /// <summary>The longest question of a poll, in characters (ADR-0146), as the title of a link card.</summary>
    public const int PollQuestionMaxLength = 300;

    /// <summary>The longest text of a poll option, in characters (ADR-0146): one line on a phone.</summary>
    public const int PollOptionMaxLength = 100;

    /// <summary>
    /// The longest code of a code block, in characters (E05-15, ADR-0145): 20 000, a long listing of several hundred
    /// lines, while a post stays a text to read and not a file store.
    /// </summary>
    public const int CodeMaxLength = 20_000;

    /// <summary>
    /// The languages a code block is highlighted in (E05-15, ADR-0145), by their highlight.js names; <c>plain</c> is
    /// code without highlighting. The client's list (frontend/utils/code-languages.ts) is the same.
    /// </summary>
    public static readonly IReadOnlyList<string> CodeLanguages =
    [
        "plain", "bash", "c", "cpp", "csharp", "css", "go", "java", "javascript", "json", "kotlin", "markdown", "php",
        "python", "ruby", "rust", "sql", "swift", "typescript", "xml", "yaml",
    ];

    /// <summary>
    /// The longest title, description and site name of a link card (E05-13, ADR-0144): those of a link preview
    /// (ADR-0138), since the server fills the card from one. The schema only bounds the fields; what they hold is what
    /// the server read on saving the post, never what the client sent.
    /// </summary>
    public const int LinkTitleMaxLength = 300;

    public const int LinkDescriptionMaxLength = 1000;

    public const int LinkSiteNameMaxLength = 200;

    /// <summary>The longest title of an embed, in characters (E05-14, ADR-0140), as the title of a link preview.</summary>
    public const int EmbedTitleMaxLength = 300;

    /// <summary>
    /// The most pictures one gallery holds (E05-12, ADR-0133): ten, as many as one Telegram album, so a gallery can
    /// cross the bridge as one message.
    /// </summary>
    public const int GalleryMaxItems = 10;

    /// <summary>The longest caption of an image, in characters a reader sees (E05-06, ADR-0049).</summary>
    public const int ImageCaptionMaxLength = 300;

    /// <summary>The longest side of an image the block may describe, in pixels.</summary>
    public const int ImageMaxSide = 20_000;

    /// <summary>The deepest nesting of a list item: one level under the top (E05-04, ADR-0033).</summary>
    public const int MaxListLevel = 1;

    /// <summary>
    /// Version 1, the blocks of milestone M1: text, H2 and H3 headings, list, quote and delimiter (E05-02…E05-05) and
    /// one image with a caption (E05-06, ADR-0049). The gallery (E05-12, ADR-0133) and the video (E06-14, ADR-0136) are new
    /// block types, so they join this version without changing stored documents, as do the embed (E05-14, ADR-0140) and
    /// the link card (E05-13, ADR-0144), the code block (E05-15, ADR-0145), the poll (E05-16, ADR-0146) and the callout,
    /// warning and spoiler (E05-17, ADR-0147), the formula (E05-26, ADR-0151), the footnotes (E05-27, ADR-0152), the table (E05-28, ADR-0153), the audio
    /// and the file (E05-18, ADR-0158), the person and the number (E05-19, ADR-0159) and the embedded post (E05-20, ADR-0160). The rest
    /// come with their tasks.
    /// </summary>
    public static BlockSchemaSet V1(InlineHtml html) => new(1,
    [
        new BlockSchema(Paragraph, new InlineHtmlField("text", html)),
        new BlockSchema(Header, new InlineHtmlField("text", html), new IntegerChoiceField("level", [2, 3])),
        new BlockSchema(
            List,
            new ChoiceField("style", ["unordered", "ordered"]),
            new InlineHtmlListField("items", html),
            new LevelListField("levels", MaxListLevel)) { Check = CheckListLevels },
        new BlockSchema(Quote, new InlineHtmlField("text", html), new InlineHtmlField("caption", html, defaultValue: string.Empty)),
        new BlockSchema(Delimiter),
        new BlockSchema(
            Image,
            new MediaIdField("media"),
            new PixelSizeField("width", ImageMaxSide),
            new PixelSizeField("height", ImageMaxSide),
            new InlineHtmlField("caption", html, defaultValue: string.Empty, maxTextLength: ImageCaptionMaxLength)),
        new BlockSchema(
            Gallery,
            new GalleryItemsField("items", GalleryMaxItems, ImageMaxSide),
            new InlineHtmlField("caption", html, defaultValue: string.Empty, maxTextLength: ImageCaptionMaxLength)),
        new BlockSchema(
            Video,
            new MediaIdField("media"),
            new InlineHtmlField("caption", html, defaultValue: string.Empty, maxTextLength: ImageCaptionMaxLength)),
        new BlockSchema(
            Audio,
            new MediaIdField("media"),
            new InlineHtmlField("caption", html, defaultValue: string.Empty, maxTextLength: ImageCaptionMaxLength)),

        // The name and the size are those of the upload (ADR-0158): the module that stores the document checks them.
        new BlockSchema(
            File,
            new MediaIdField("media"),
            new PlainTextField("name", FileNameMaxLength, defaultValue: string.Empty),
            new FileSizeField("size")),
        new BlockSchema(
            Embed,
            new ChoiceField("service", [.. EmbedLinks.Services, EmbedLinks.Card]),
            new PlainTextField("id", 64, defaultValue: string.Empty),
            new LinkField("url"),
            new PlainTextField("title", EmbedTitleMaxLength, defaultValue: string.Empty),
            new InlineHtmlField("caption", html, defaultValue: string.Empty, maxTextLength: ImageCaptionMaxLength))
        {
            Check = CheckEmbed,
        },
        new BlockSchema(
            Link,
            new LinkField("url"),
            new PlainTextField("title", LinkTitleMaxLength, defaultValue: string.Empty),
            new PlainTextField("description", LinkDescriptionMaxLength, defaultValue: string.Empty),
            new PlainTextField("siteName", LinkSiteNameMaxLength, defaultValue: string.Empty),
            new OptionalMediaIdField("image")),
        new BlockSchema(
            Code,
            new CodeTextField("code", CodeMaxLength),
            new ChoiceField("language", CodeLanguages, defaultValue: "plain")),
        new BlockSchema(
            Poll,
            new OptionalIdField("poll"),
            new PlainTextField("question", PollQuestionMaxLength),
            new PollOptionsField("options", PollMinOptions, PollMaxOptions, PollOptionMaxLength),
            new BooleanField("anonymous", false),
            new BooleanField("multiple", false))
        {
            Check = CheckPoll,
        },
        new BlockSchema(Callout, new InlineHtmlField("text", html)),
        new BlockSchema(Warning, new InlineHtmlField("text", html)),
        new BlockSchema(Spoiler, new InlineHtmlField("text", html)),

        // LaTeX source as plain text, never HTML (ADR-0151): the site's server draws it; what it draws is never stored.
        new BlockSchema(Formula, new CodeTextField("latex", FormulaMaxLength)),

        // The entries of the footnotes the text marks (ADR-0152); the document is put right across blocks below.
        new BlockSchema(
            Footnotes,
            new FootnoteItemsField("items", html, Blocks.Footnotes.MaxItems, Blocks.Footnotes.TextMaxLength)),

        // Rows of the same number of cells (ADR-0153): the editor pads a short row, the server refuses one.
        new BlockSchema(
            Table,
            new BooleanField("withHeadings", false),
            new TableCellsField("content", html, TableMaxColumns, TableMaxRows, TableMaxTextLength)),

        // The photo is the author's own upload (ADR-0159): the module that stores the document checks it.
        new BlockSchema(
            Person,
            new OptionalMediaIdField("photo"),
            new PlainTextField("name", PersonNameMaxLength),
            new InlineHtmlField("caption", html, defaultValue: string.Empty, maxTextLength: ImageCaptionMaxLength))
        {
            Check = (data, path, errors) => CheckFilled(data, path, "name", "A person needs a name.", errors),
        },
        new BlockSchema(
            Number,
            new PlainTextField("value", NumberValueMaxLength),
            new InlineHtmlField("caption", html, defaultValue: string.Empty, maxTextLength: ImageCaptionMaxLength))
        {
            Check = (data, path, errors) => CheckFilled(data, path, "value", "A number block needs its value.", errors),
        },

        // Any id is taken (ADR-0160): what it names, and whether the reader may see it, is decided when it is read.
        new BlockSchema(EmbeddedPost, new IdField("post")),
    ])
    {
        Check = (schemas, blocks, errors) =>
        {
            Blocks.Footnotes.Reconcile(schemas, blocks, errors);
            InlineFormulas.Check(schemas, blocks, errors);
            FormulaBlocks.Check(blocks, errors);
        },
    };

    // A poll asks something (ADR-0146); the ids of the poll and its options are the Polls module's to check on saving.
    private static void CheckPoll(JsonObject data, string path, ICollection<BlockDocumentError> errors)
    {
        if (data["question"]!.GetValue<string>().Length == 0)
        {
            errors.Add(new(JsonObjects.Child(path, "question"), "A poll needs its question."));
        }
    }

    // A plain text field the block cannot go without (ADR-0159): the name of a person, the value of a number.
    private static void CheckFilled(
        JsonObject data, string path, string field, string message, ICollection<BlockDocumentError> errors)
    {
        if (data[field]!.GetValue<string>().Length == 0)
        {
            errors.Add(new(JsonObjects.Child(path, field), message));
        }
    }

    // An embed is what the server recognises in its link, never what the client says (ADR-0140): the service and the
    // id must be those of the allow list for the link, and the link is stored in the service's canonical form. A card
    // (a link the list does not embed) has no id.
    private static void CheckEmbed(JsonObject data, string path, ICollection<BlockDocumentError> errors)
    {
        var service = data["service"]!.GetValue<string>();
        var id = data["id"]!.GetValue<string>();
        var url = data["url"]!.GetValue<string>();
        if (service == EmbedLinks.Card)
        {
            if (id.Length > 0)
            {
                errors.Add(new(JsonObjects.Child(path, "id"), "A link card has no id."));
            }

            return;
        }

        if (EmbedLinks.Recognize(url) is not { } link || link.Service != service
            || !string.Equals(link.Id, id, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add(new(JsonObjects.Child(path, "url"), $"Must be a link of {service} with the id given."));
            return;
        }

        data["id"] = link.Id;
        data["url"] = link.Url;
    }

    // A list's levels are empty (every item at the top, as in documents saved before E05-04) or one per item; the first
    // item has no parent, so it is at the top (ADR-0033).
    private static void CheckListLevels(JsonObject data, string path, ICollection<BlockDocumentError> errors)
    {
        var levels = data["levels"]!.AsArray();
        if (levels.Count == 0)
        {
            return;
        }

        var levelsPath = JsonObjects.Child(path, "levels");
        if (levels.Count != data["items"]!.AsArray().Count)
        {
            errors.Add(new(levelsPath, "Must be empty or give one level per item."));
        }
        else if (levels[0]!.GetValue<int>() != 0)
        {
            errors.Add(new($"{levelsPath}[0]", "The first item cannot be nested."));
        }
    }

    /// <summary>All released versions, oldest first.</summary>
    public static IReadOnlyList<BlockSchemaSet> All(InlineHtml html) => [V1(html)];
}
