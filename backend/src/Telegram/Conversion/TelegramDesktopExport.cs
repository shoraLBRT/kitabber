using System.Globalization;
using System.Text;
using System.Text.Json;
using Platform.Telegram.Contracts;

namespace Platform.Telegram.Conversion;

/// <summary>A channel exported by Telegram Desktop: its id as the Bot API writes it and its posts, oldest first.</summary>
/// <param name="ChannelId">Negative, <c>-100…</c>, as in <see cref="TelegramChat.Id"/>.</param>
/// <param name="Title">The name of the channel at the time of the export.</param>
/// <param name="Messages">The posts as the gateway would describe them; a file's <see cref="TelegramMedia.FileId"/> is its
/// path inside the export, empty when the export left the file out.</param>
public sealed record TelegramExport(long ChannelId, string Title, IReadOnlyList<TelegramMessageReceived> Messages);

/// <summary>
/// Reads <c>result.json</c> of a channel exported by Telegram Desktop (E19-08, ADR-0253) into the messages of the gateway's
/// contract, so the export goes through the same converter (<see cref="TelegramPostConverter"/>) and the same import as the
/// history the gateway reads. The format is not described officially; it is read from the source of Telegram Desktop
/// (ADR-0003, Ф16): text as pieces with their types, files as paths, no sign of an album — an album is guessed from
/// neighbouring numbers sent in the same second.
/// </summary>
public static class TelegramDesktopExport
{
    /// <summary>The parts of an album at most, as Telegram allows.</summary>
    public const int AlbumLimit = 10;

    /// <summary>The prefix of <see cref="TelegramMedia.FileUniqueId"/> of a file from an export.</summary>
    public const string FileKeyPrefix = "tdx:";

    private const long _channelIdBase = 1_000_000_000_000;

    // The kinds of files that Telegram puts into one album.
    private static readonly HashSet<string> _albumKinds = new(StringComparer.Ordinal) { "photo", "video", "document", "audio" };

    // The export's names of the text pieces whose Bot API name differs.
    private static readonly Dictionary<string, string> _entityTypes = new(StringComparer.Ordinal)
    {
        ["link"] = "url",
        ["phone"] = "phone_number",
        ["mention_name"] = "text_mention",
    };

    // What the contract does not carry, by the export's name, as the Bot API names it.
    private static readonly (string Export, string BotApi)[] _otherContent =
    [
        ("contact_information", "contact"),
        ("location_information", "location"),
        ("place_name", "venue"),
        ("game_title", "game"),
        ("invoice_information", "invoice"),
        ("todo_list", "checklist"),
    ];

    /// <summary>
    /// The channel of an export of one channel; <c>null</c> when this is not one — another kind of chat, the export of a
    /// whole account, or not an export at all.
    /// </summary>
    public static TelegramExport? Read(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("type", out var type)
            || type.GetString() is not ("public_channel" or "private_channel")
            || !root.TryGetProperty("id", out var id)
            || !TryLong(id, out var bare)
            || !root.TryGetProperty("messages", out var messages)
            || messages.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var channelId = bare < 0 ? bare : -(_channelIdBase + bare);
        var title = root.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String ? name.GetString()! : string.Empty;
        var chat = new TelegramChat(channelId, TelegramChatKind.Channel, title, null);
        var read = new List<TelegramMessageReceived>();
        foreach (var message in messages.EnumerateArray())
        {
            if (Message(message, chat) is { } post)
            {
                read.Add(post);
            }
        }

        return new TelegramExport(channelId, title, Albums([.. read.OrderBy(m => m.MessageId)]));
    }

    /// <summary>
    /// Whether the path a message gives is a plain relative path inside the export: no climbing out (<c>..</c>), no root,
    /// no drive, no backslash. Anything else is treated as a missing file and never opened.
    /// </summary>
    public static bool IsSafePath(string? path) =>
        !string.IsNullOrEmpty(path)
        && path.Length <= 1024
        && !path.StartsWith('/')
        && !path.Contains('\\', StringComparison.Ordinal)
        && !path.Contains(':', StringComparison.Ordinal)
        && !path.Contains('\0', StringComparison.Ordinal)
        && path.Split('/').All(part => part.Length > 0 && part != "." && part != "..");

    private static TelegramMessageReceived? Message(JsonElement message, TelegramChat chat)
    {
        if (message.ValueKind != JsonValueKind.Object
            || !message.TryGetProperty("type", out var type) || type.GetString() != "message"
            || !message.TryGetProperty("id", out var idValue) || !TryLong(idValue, out var id) || id is <= 0 or > int.MaxValue
            || Moment(message, "date_unixtime", "date") is not { } sentAt)
        {
            return null;
        }

        var (text, entities) = Text(message);
        var poll = Poll(message);
        var media = Media(message, chat.Id, (int)id);
        return new TelegramMessageReceived
        {
            UpdateId = 0,
            ReceivedAt = sentAt,
            Chat = chat,
            MessageId = (int)id,
            SentAt = sentAt,
            EditedAt = Moment(message, "edited_unixtime", "edited"),
            ReplyToMessageId = message.TryGetProperty("reply_to_message_id", out var reply) && TryLong(reply, out var to)
                && to is > 0 and <= int.MaxValue ? (int)to : null,
            Forward = Forward(message),
            Text = poll is null ? text : string.Empty,
            Entities = poll is null ? entities : [],
            Media = media,
            Poll = poll,
            OtherContent = [.. _otherContent.Where(c => message.TryGetProperty(c.Export, out _)).Select(c => c.BotApi)],
        };
    }

    private static DateTimeOffset? Moment(JsonElement message, string unixName, string localName)
    {
        if (message.TryGetProperty(unixName, out var unix) && TryLong(unix, out var seconds) && seconds > 0)
        {
            return DateTimeOffset.FromUnixTimeSeconds(seconds);
        }

        // Old exports have only the local time of the computer; it is taken as UTC.
        return message.TryGetProperty(localName, out var local) && local.ValueKind == JsonValueKind.String
            && DateTime.TryParse(local.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at)
            ? new DateTimeOffset(at, TimeSpan.Zero)
            : null;
    }

    // The text and its markup: the export writes the text as pieces with types; a piece's offset is the length before it.
    private static (string Text, IReadOnlyList<TelegramTextEntity> Entities) Text(JsonElement message)
    {
        IEnumerable<JsonElement> pieces;
        if (message.TryGetProperty("text_entities", out var listed) && listed.ValueKind == JsonValueKind.Array)
        {
            pieces = listed.EnumerateArray();
        }
        else if (message.TryGetProperty("text", out var text))
        {
            pieces = text.ValueKind switch
            {
                JsonValueKind.String => [text],
                JsonValueKind.Array => text.EnumerateArray(),
                _ => [],
            };
        }
        else
        {
            pieces = [];
        }

        var written = new StringBuilder();
        var entities = new List<TelegramTextEntity>();
        foreach (var piece in pieces)
        {
            string? part;
            string kind = "plain";
            if (piece.ValueKind == JsonValueKind.String)
            {
                part = piece.GetString();
            }
            else if (piece.ValueKind == JsonValueKind.Object)
            {
                part = String(piece, "text");
                kind = String(piece, "type") ?? "plain";
            }
            else
            {
                continue;
            }

            if (string.IsNullOrEmpty(part))
            {
                continue;
            }

            var offset = written.Length;
            written.Append(part);
            if (kind is "plain" or "unknown" or "bank_card")
            {
                continue;
            }

            if (kind == "blockquote" && piece.TryGetProperty("collapsed", out var collapsed) && collapsed.ValueKind == JsonValueKind.True)
            {
                kind = "expandable_blockquote";
            }

            entities.Add(new TelegramTextEntity(
                _entityTypes.GetValueOrDefault(kind, kind),
                offset,
                part.Length,
                kind == "text_link" ? String(piece, "href") : null,
                kind == "pre" ? String(piece, "language") is { Length: > 0 } language ? language : null : null));
        }

        return (written.ToString(), entities);
    }

    private static TelegramPoll? Poll(JsonElement message)
    {
        if (!message.TryGetProperty("poll", out var poll) || poll.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var options = poll.TryGetProperty("answers", out var answers) && answers.ValueKind == JsonValueKind.Array
            ? answers.EnumerateArray().Select(a => a.ValueKind == JsonValueKind.Object ? String(a, "text") : null)
                .Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t!).ToList()
            : [];
        // The export tells neither whether the voters are hidden nor whether several options may be chosen.
        return new TelegramPoll(String(poll, "question") ?? string.Empty, options, Anonymous: true, Multiple: false);
    }

    private static TelegramMedia? Media(JsonElement message, long channelId, int id)
    {
        string kind;
        string? path;
        long? size;
        if (message.TryGetProperty("photo", out var photo))
        {
            kind = "photo";
            path = photo.ValueKind == JsonValueKind.String ? photo.GetString() : null;
            size = Number(message, "photo_file_size");
        }
        else if (message.TryGetProperty("file", out var file))
        {
            kind = String(message, "media_type") switch
            {
                "animation" => "animation",
                "video_file" => "video",
                "video_message" => "video_note",
                "voice_message" => "voice",
                "audio_file" => "audio",
                "sticker" => "sticker",
                _ => "document",
            };
            path = file.ValueKind == JsonValueKind.String ? file.GetString() : null;
            size = Number(message, "file_size");
        }
        else
        {
            return null;
        }

        // A file the export left out is named "(File not included. …)" or "(File exceeds maximum size. …)".
        var included = IsSafePath(path) && !path!.StartsWith('(');
        return new TelegramMedia(kind, included ? path! : string.Empty, FileKey(channelId, id))
        {
            Size = size,
            MimeType = String(message, "mime_type"),
            FileName = String(message, "file_name") ?? (included ? path!.Split('/')[^1] : null),
            Width = (int?)Number(message, "width"),
            Height = (int?)Number(message, "height"),
            DurationSeconds = (int?)Number(message, "duration_seconds"),
            Spoiler = message.TryGetProperty("media_spoiler", out var spoiler) && spoiler.ValueKind == JsonValueKind.True,
        };
    }

    /// <summary>The key of a post's file from an export: the same in every export of the channel, so a repeat finds its copy.</summary>
    public static string FileKey(long channelId, int messageId) =>
        string.Create(CultureInfo.InvariantCulture, $"{FileKeyPrefix}{channelId}:{messageId}");

    private static TelegramForward? Forward(JsonElement message)
    {
        if (!message.TryGetProperty("forwarded_from", out _) && !message.TryGetProperty("forwarded_from_id", out _))
        {
            return null;
        }

        // "channel123" is a channel; a person or a hidden sender has no chat.
        var from = String(message, "forwarded_from_id");
        long? chatId = from is { Length: > 7 } && from.StartsWith("channel", StringComparison.Ordinal)
            && long.TryParse(from.AsSpan(7), NumberStyles.None, CultureInfo.InvariantCulture, out var bare)
                ? -(_channelIdBase + bare)
                : null;
        return new TelegramForward(chatId, null, Automatic: false);
    }

    // An album is guessed (Ф16): files of the album kinds with neighbouring numbers, sent in the same second.
    private static List<TelegramMessageReceived> Albums(List<TelegramMessageReceived> messages)
    {
        var result = new List<TelegramMessageReceived>(messages.Count);
        var start = 0;
        while (start < messages.Count)
        {
            var end = start + 1;
            while (end < messages.Count && end - start < AlbumLimit && InAlbum(messages[end - 1], messages[end]))
            {
                end++;
            }

            var album = end - start > 1 ? string.Create(CultureInfo.InvariantCulture, $"{FileKeyPrefix}{messages[start].MessageId}") : null;
            for (var i = start; i < end; i++)
            {
                result.Add(album is null ? messages[i] : messages[i] with { AlbumId = album });
            }

            start = end;
        }

        return result;

        static bool InAlbum(TelegramMessageReceived before, TelegramMessageReceived next) =>
            next.MessageId == before.MessageId + 1
            && next.SentAt == before.SentAt
            && before.Media is { } a && _albumKinds.Contains(a.Kind)
            && next.Media is { } b && _albumKinds.Contains(b.Kind)
            && before.Forward is null && next.Forward is null;
    }

    private static string? String(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static long? Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && TryLong(value, out var number) && number is >= 0 and <= int.MaxValue ? number : null;

    // Numbers come as numbers, and the unix times as strings of digits.
    private static bool TryLong(JsonElement value, out long number)
    {
        number = 0;
        return value.ValueKind switch
        {
            JsonValueKind.Number => value.TryGetInt64(out number),
            JsonValueKind.String => long.TryParse(value.GetString(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out number),
            _ => false,
        };
    }
}
