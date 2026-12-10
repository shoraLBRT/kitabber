using System.Text;
using System.Text.Json.Nodes;
using Platform.Telegram.Contracts;

namespace Platform.Telegram.Conversion;

/// <summary>
/// Turns a message of a channel — or the parts of an album — into a post (FR-TG-3, ADR-0239). Pure rules: the files are
/// copied before (#223) and given as <see cref="TelegramStoredMedia"/>; what does not cross is named in a note at the end
/// with a link to the original, so the post is never lost. The limits repeat those of the Editor's block schemas
/// (ADR-0133, ADR-0145, ADR-0146) and of a post's title; the tests hold them equal.
/// </summary>
public static partial class TelegramPostConverter
{
    /// <summary>The version of the block schemas the document is written in.</summary>
    public const int DocumentVersion = 1;

    /// <summary>The longest title of a post, in characters: a longer first line stays text.</summary>
    public const int TitleMaxLength = 120;

    public const int GalleryMaxItems = 10;

    public const int PollMinOptions = 2;

    public const int PollMaxOptions = 10;

    public const int PollQuestionMaxLength = 300;

    public const int PollOptionMaxLength = 100;

    /// <summary>The languages of a code block, by their highlight.js names: <c>plain</c> is code without highlighting.</summary>
    public static readonly IReadOnlyList<string> CodeLanguages =
    [
        "plain", "bash", "c", "cpp", "csharp", "css", "go", "java", "javascript", "json", "kotlin", "markdown", "php",
        "python", "ruby", "rust", "sql", "swift", "typescript", "xml", "yaml",
    ];

    // The other names Telegram's clients and authors give these languages.
    private static readonly Dictionary<string, string> _languageAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["sh"] = "bash",
        ["shell"] = "bash",
        ["zsh"] = "bash",
        ["console"] = "bash",
        ["h"] = "c",
        ["c++"] = "cpp",
        ["cc"] = "cpp",
        ["hpp"] = "cpp",
        ["cs"] = "csharp",
        ["c#"] = "csharp",
        ["dotnet"] = "csharp",
        ["golang"] = "go",
        ["js"] = "javascript",
        ["jsx"] = "javascript",
        ["node"] = "javascript",
        ["kt"] = "kotlin",
        ["kts"] = "kotlin",
        ["md"] = "markdown",
        ["py"] = "python",
        ["python3"] = "python",
        ["rb"] = "ruby",
        ["rs"] = "rust",
        ["ts"] = "typescript",
        ["tsx"] = "typescript",
        ["html"] = "xml",
        ["xhtml"] = "xml",
        ["svg"] = "xml",
        ["yml"] = "yaml",
        ["text"] = "plain",
        ["txt"] = "plain",
    };

    // What the reader is told is missing, by the Bot API's name of the content.
    private static readonly Dictionary<string, string> _contentNames = new(StringComparer.Ordinal)
    {
        ["poll"] = "опрос",
        ["rich_message"] = "блочная разметка",
        ["checklist"] = "список задач",
        ["paid_media"] = "платные медиа",
        ["live_photo"] = "живое фото",
        ["location"] = "геопозиция",
        ["venue"] = "место на карте",
        ["contact"] = "контакт",
        ["dice"] = "кубик",
        ["game"] = "игра",
        ["story"] = "история",
        ["invoice"] = "счёт",
        ["giveaway"] = "розыгрыш",
        ["giveaway_winners"] = "итоги розыгрыша",
    };

    private static readonly Dictionary<string, string> _mediaNames = new(StringComparer.Ordinal)
    {
        ["photo"] = "фото",
        ["video"] = "видео",
        ["animation"] = "GIF",
        ["video_note"] = "видеосообщение",
        ["audio"] = "аудио",
        ["voice"] = "голосовое сообщение",
        ["document"] = "файл",
        ["sticker"] = "стикер",
    };

    /// <summary>
    /// The files the post shows, which are to be copied before <see cref="Convert"/>: not a sticker, nor a file hidden
    /// under a spoiler, since the post names those with a link instead.
    /// </summary>
    public static IReadOnlyList<TelegramMedia> MediaToStore(IEnumerable<TelegramMessageReceived> parts) =>
        [
            .. Latest(parts)
                .SelectMany(m => (m.Media is { } media ? [media] : Enumerable.Empty<TelegramMedia>())
                    .Concat(RichMedia(m.RichMessage?.Blocks ?? [])))
                .Where(Shown)
                .DistinctBy(m => m.FileUniqueId, StringComparer.Ordinal),
        ];

    /// <summary>
    /// The post of a message or of the parts of one album, given in any order and possibly in several versions: the
    /// latest version of each part counts, the parts go by their numbers. <paramref name="stored"/> is keyed by
    /// <see cref="TelegramMedia.FileUniqueId"/>.
    /// </summary>
    public static TelegramPostContent Convert(
        IEnumerable<TelegramMessageReceived> parts, IReadOnlyDictionary<string, TelegramStoredMedia> stored)
    {
        ArgumentNullException.ThrowIfNull(stored);
        var messages = Latest(parts);
        if (messages.Count == 0)
        {
            throw new ArgumentException("A post needs at least one message.", nameof(parts));
        }

        if (messages.Select(m => m.Chat.Id).Distinct().Count() > 1)
        {
            throw new ArgumentException("The parts of one post come from one chat.", nameof(parts));
        }

        // A title is taken only when something stays under it; a post of a bold line alone is a short post.
        var post = Build(messages, stored, takeTitle: true);
        return post.Title is not null && post.Document["blocks"]!.AsArray().Count == 0
            ? Build(messages, stored, takeTitle: false)
            : post;
    }

    private static TelegramPostContent Build(
        List<TelegramMessageReceived> messages,
        IReadOnlyDictionary<string, TelegramStoredMedia> stored,
        bool takeTitle)
    {
        var blocks = new BlockList();
        var missing = new List<string>();
        AddMedia(messages, stored, blocks, missing);

        string? title = null;
        var first = true;
        foreach (var message in messages.Where(m => m.Text.Length > 0))
        {
            var text = new TelegramText(message.Text, message.Entities);
            var start = 0;
            if (first && takeTitle)
            {
                (title, start) = TitleOf(text);
            }

            AddText(text, start, blocks);
            first = false;
        }

        // The block markup follows the text; its opening heading is the title when the text gave none.
        var context = new Context(stored, blocks, missing);
        foreach (var message in messages.Where(m => m.RichMessage is not null))
        {
            var skip = 0;
            if (first && takeTitle)
            {
                (title, skip) = RichTitleOf(message.RichMessage!);
            }

            AddRich(message.RichMessage!.Blocks.Skip(skip), context);
            first = false;
        }

        foreach (var message in messages)
        {
            if (message.Poll is { } poll && !TryAddPoll(poll, blocks))
            {
                missing.Add(_contentNames["poll"]);
            }

            missing.AddRange(message.OtherContent.Select(c => _contentNames.GetValueOrDefault(c, $"содержимое «{c}»")));
            if (message is { Text.Length: 0, Media: null, Poll: null, RichMessage: null, OtherContent.Count: 0 })
            {
                missing.Add("содержимое неизвестного вида");
            }
        }

        if (missing.Count > 0)
        {
            var link = TelegramLinks.Message(messages[0].Chat, messages[0].MessageId);
            var note = new StringBuilder("Не перенесено: ").AppendJoin(", ", missing.Distinct().Select(Escape))
                .Append(". <a href=\"").Append(Escape(link.AbsoluteUri)).Append("\">Открыть оригинал в Telegram</a>");
            blocks.Add("callout", new JsonObject { ["text"] = note.ToString() });
        }

        return new TelegramPostContent(
            title, new JsonObject { ["version"] = DocumentVersion, ["blocks"] = blocks.Blocks });
    }

    // The first line is the title when it is short, wholly bold and not a quote or code (FR-TG-3).
    private static (string? Title, int BodyStart) TitleOf(TelegramText text)
    {
        var lineEnd = text.Value.IndexOf('\n', StringComparison.Ordinal);
        var end = lineEnd < 0 ? text.Value.Length : lineEnd;
        var line = string.Join(' ', text.Value[..end].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (line.Length == 0 || line.Length > TitleMaxLength || !text.IsBold(0, end) || text.HasBlockIn(0, end))
        {
            return (null, 0);
        }

        return (line, lineEnd < 0 ? text.Value.Length : lineEnd + 1);
    }

    // Paragraphs are parted by empty lines; code and quotes are blocks of their own wherever they stand.
    private static void AddText(TelegramText text, int start, BlockList blocks)
    {
        var position = start;
        foreach (var span in text.BlockSpans(start))
        {
            AddParagraphs(text, position, span.Start, blocks);
            var (from, to) = text.Trim(span.Start, span.End);
            if (from < to && span.Entity.Type == "pre")
            {
                // Code keeps its indentation: only the empty lines around it go.
                var code = text.Value[span.Start..span.End].Trim('\n').TrimEnd();
                blocks.Add("code", new JsonObject { ["code"] = code, ["language"] = Language(span.Entity.Language) });
            }
            else if (from < to)
            {
                blocks.Add(
                    text.HasSpoilerIn(from, to) ? "spoiler" : "quote", new JsonObject { ["text"] = text.Html(from, to) });
            }

            position = span.End;
        }

        AddParagraphs(text, position, text.Value.Length, blocks);
    }

    private static void AddParagraphs(TelegramText text, int start, int end, BlockList blocks)
    {
        var paragraphStart = -1;
        var lastText = -1;
        var lineStart = start;
        while (lineStart <= end)
        {
            var newline = text.Value.IndexOf('\n', lineStart, end - lineStart);
            var lineEnd = newline < 0 ? end : newline;
            var (from, to) = text.Trim(lineStart, lineEnd);
            if (from < to)
            {
                paragraphStart = paragraphStart < 0 ? lineStart : paragraphStart;
                lastText = lineEnd;
            }
            else if (paragraphStart >= 0)
            {
                AddParagraph(text, paragraphStart, lastText, blocks);
                paragraphStart = -1;
            }

            if (newline < 0)
            {
                break;
            }

            lineStart = newline + 1;
        }

        if (paragraphStart >= 0)
        {
            AddParagraph(text, paragraphStart, lastText, blocks);
        }
    }

    // A paragraph with a hidden part is hidden whole: the editor has no spoiler inside a line, and showing it would
    // undo what the author hid.
    private static void AddParagraph(TelegramText text, int start, int end, BlockList blocks)
    {
        var (from, to) = text.Trim(start, end);
        blocks.Add(
            text.HasSpoilerIn(from, to) ? "spoiler" : "paragraph", new JsonObject { ["text"] = text.Html(from, to) });
    }

    // Telegram shows the files above the caption; photos next to each other become a gallery.
    private static void AddMedia(
        List<TelegramMessageReceived> messages,
        IReadOnlyDictionary<string, TelegramStoredMedia> stored,
        BlockList blocks,
        List<string> missing)
    {
        var photos = new List<JsonObject>();
        foreach (var media in messages.Select(m => m.Media).OfType<TelegramMedia>())
        {
            var name = _mediaNames.GetValueOrDefault(media.Kind, $"файл «{media.Kind}»");
            if (!Shown(media) || !stored.TryGetValue(media.FileUniqueId, out var copy)
                || (media.Kind == "photo" && media is not { Width: > 0, Height: > 0 }))
            {
                missing.Add(Missing(media, name));
                continue;
            }

            var id = copy.MediaId.ToString("D");
            if (media.Kind == "photo")
            {
                photos.Add(new JsonObject { ["media"] = id, ["width"] = media.Width, ["height"] = media.Height });
                continue;
            }

            FlushPhotos(photos, blocks);
            switch (media.Kind)
            {
                case "video" or "animation" or "video_note":
                    blocks.Add("video", new JsonObject { ["media"] = id });
                    break;
                case "audio" or "voice":
                    blocks.Add("audio", new JsonObject { ["media"] = id });
                    break;
                default:
                    blocks.Add("file", new JsonObject
                    {
                        ["media"] = id,
                        ["name"] = media.FileName ?? string.Empty,
                        ["size"] = copy.Size,
                    });
                    break;
            }
        }

        FlushPhotos(photos, blocks);
    }

    private static string Missing(TelegramMedia media, string name)
    {
        var described = string.IsNullOrWhiteSpace(media.FileName) ? name : $"{name} «{media.FileName.Trim()}»";
        return media.Spoiler ? described + " под спойлером" : described;
    }

    private static void FlushPhotos(List<JsonObject> photos, BlockList blocks)
    {
        if (photos.Count == 1)
        {
            blocks.Add("image", photos[0]);
        }
        else
        {
            foreach (var chunk in photos.Chunk(GalleryMaxItems))
            {
                blocks.Add("gallery", new JsonObject { ["items"] = new JsonArray([.. chunk]) });
            }
        }

        photos.Clear();
    }

    // A poll the editor cannot hold — more options than ten, repeated ones — stays in Telegram and is named in the note.
    private static bool TryAddPoll(TelegramPoll poll, BlockList blocks)
    {
        var question = poll.Question.Trim();
        var options = poll.Options.Select(o => o.Trim()).ToList();
        if (question.Length is 0 or > PollQuestionMaxLength
            || options.Count is < PollMinOptions or > PollMaxOptions
            || options.Any(o => o.Length is 0 or > PollOptionMaxLength)
            || options.Distinct(StringComparer.OrdinalIgnoreCase).Count() != options.Count)
        {
            return false;
        }

        blocks.Add("poll", new JsonObject
        {
            ["question"] = question,
            ["options"] = new JsonArray([.. options.Select(o => new JsonObject { ["text"] = o })]),
            ["anonymous"] = poll.Anonymous,
            ["multiple"] = poll.Multiple,
        });
        return true;
    }

    private static string Language(string? language)
    {
        var name = language?.Trim() ?? string.Empty;
        if (CodeLanguages.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            return name.ToLowerInvariant();
        }

        return _languageAliases.GetValueOrDefault(name, "plain");
    }

    private static bool Shown(TelegramMedia media) => media is { Spoiler: false } && media.Kind != "sticker";

    private static List<TelegramMessageReceived> Latest(IEnumerable<TelegramMessageReceived> parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        return
        [
            .. parts.GroupBy(m => (m.Chat.Id, m.MessageId))
                .Select(versions => versions.Aggregate((a, b) => b.Supersedes(a.RevisedAt, a.UpdateId) ? b : a))
                .OrderBy(m => m.MessageId),
        ];
    }

    private static string Escape(string text) =>
        text.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal).Replace("\"", "&quot;", StringComparison.Ordinal);

    private sealed class BlockList
    {
        public JsonArray Blocks { get; } = [];

        public void Add(string type, JsonObject data) =>
            Blocks.Add(new JsonObject { ["id"] = $"tg-{Blocks.Count + 1}", ["type"] = type, ["data"] = data });
    }
}
