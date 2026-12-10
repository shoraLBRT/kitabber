using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Platform.Telegram.Contracts;

namespace Platform.Telegram.Gateway.BotApi;

/// <summary>Turns an update of the Bot API into an event of the core's contract.</summary>
internal static class BotApiUpdateReader
{
    // Content a post can consist of that the contract does not carry yet.
    private static readonly string[] _otherContent =
    [
        "checklist", "paid_media", "live_photo", "location", "venue", "contact", "dice", "game",
        "story", "invoice", "giveaway", "giveaway_winners",
    ];

    // Notes of Telegram about the chat itself. They are listed, and not guessed by the lack of content: a message of a
    // kind that appears tomorrow must reach the core, which can at least link to the original.
    private static readonly string[] _service =
    [
        "new_chat_members", "left_chat_member", "new_chat_title", "new_chat_photo", "delete_chat_photo",
        "group_chat_created", "supergroup_chat_created", "channel_chat_created", "message_auto_delete_timer_changed",
        "migrate_to_chat_id", "migrate_from_chat_id", "pinned_message", "successful_payment", "refunded_payment",
        "users_shared", "chat_shared", "gift", "unique_gift", "connected_website", "write_access_allowed",
        "proximity_alert_triggered", "boost_added", "chat_background_set", "checklist_tasks_done", "checklist_tasks_added",
        "direct_message_price_changed", "paid_message_price_changed", "forum_topic_created", "forum_topic_edited",
        "forum_topic_closed", "forum_topic_reopened", "general_forum_topic_hidden", "general_forum_topic_unhidden",
        "giveaway_created", "giveaway_completed", "video_chat_scheduled", "video_chat_started", "video_chat_ended",
        "video_chat_participants_invited", "web_app_data",
    ];

    public static TelegramUpdate Read(JsonElement update, DateTimeOffset now)
    {
        // Without its number an update cannot be confirmed: the whole answer is then bad.
        if (update.ValueKind != JsonValueKind.Object
            || !update.TryGetProperty("update_id", out var number) || !number.TryGetInt64(out var id))
        {
            throw new TelegramUnavailableException(TelegramUnavailableException.BadAnswer);
        }

        try
        {
            return ReadEvent(id, update, now) is { } gatewayEvent
                ? new TelegramUpdate(id, UpdateOutcome.Event, gatewayEvent)
                : new TelegramUpdate(id, UpdateOutcome.Ignored);
        }
        catch (Exception)
        {
            // Whatever is wrong with one update must not stop the ones behind it.
            return new TelegramUpdate(id, UpdateOutcome.Malformed);
        }
    }

    private static GatewayEvent? ReadEvent(long id, JsonElement update, DateTimeOffset now)
    {
        foreach (var kind in (ReadOnlySpan<string>)["channel_post", "edited_channel_post", "message", "edited_message"])
        {
            if (update.TryGetProperty(kind, out var message))
            {
                return ReadMessage(id, message, now);
            }
        }

        return update.TryGetProperty("my_chat_member", out var access) ? ReadAccess(id, access, now) : null;
    }

    private static GatewayEvent? ReadMessage(long id, JsonElement json, DateTimeOffset now)
    {
        var message = Parse<ApiMessage>(json);
        if (ReadChat(message.Chat) is not { } chat || _service.Any(field => json.TryGetProperty(field, out _)))
        {
            return null;
        }

        // Comments of bots are not carried over (FR-TG-6). A channel or an anonymous administrator writes through a bot of
        // Telegram's own and is named in sender_chat.
        if (chat.Kind == TelegramChatKind.Group && message is { SenderChat: null, From: null or { IsBot: true } })
        {
            return null;
        }

        var received = new TelegramMessageReceived
        {
            UpdateId = id,
            ReceivedAt = now,
            Chat = chat,
            MessageId = message.MessageId,
            SentAt = DateTimeOffset.FromUnixTimeSeconds(message.Date),
            EditedAt = message.EditDate is { } edited ? DateTimeOffset.FromUnixTimeSeconds(edited) : null,
            AlbumId = message.MediaGroupId,
            ThreadId = message.MessageThreadId,
            ReplyToMessageId = message.ReplyToMessage?.MessageId,
            Sender = chat.Kind == TelegramChatKind.Channel ? null : ReadSender(message),
            Forward = ReadForward(message),
            Text = message.Text ?? message.Caption ?? string.Empty,
            Entities =
            [
                .. (message.Entities ?? message.CaptionEntities ?? [])
                    .Select(e => new TelegramTextEntity(e.Type, e.Offset, e.Length, e.Url, e.Language)),
            ],
            Media = ReadMedia(message),
            Poll = message.Poll is { } poll
                ? new TelegramPoll(
                    poll.Question, [.. poll.Options.Select(o => o.Text)], poll.IsAnonymous, poll.AllowsMultipleAnswers)
                : null,
            RichMessage = json.TryGetProperty("rich_message", out var rich) && rich.ValueKind == JsonValueKind.Object
                ? BotApiRichReader.Read(rich)
                : null,
            OtherContent = [.. _otherContent.Where(field => json.TryGetProperty(field, out _))],
        };
        return new GatewayEvent(
            EventId("message", id, chat.Id, received.MessageId, received.RevisedAt), received, received.RevisedAt);
    }

    private static GatewayEvent? ReadAccess(long id, JsonElement json, DateTimeOffset now)
    {
        var change = Parse<ApiMemberUpdate>(json);
        if (ReadChat(change.Chat) is not { } chat)
        {
            return null;
        }

        var access = change.NewChatMember.Status switch
        {
            "administrator" or "creator" => TelegramAccess.Administrator,
            "member" or "restricted" when change.NewChatMember.IsMember => TelegramAccess.Member,
            _ => TelegramAccess.None,
        };
        var at = DateTimeOffset.FromUnixTimeSeconds(change.Date);
        return new GatewayEvent(
            EventId("access", id, chat.Id, 0, at),
            new TelegramAccessChanged(id, now, at, chat, access, Person(change.From)),
            at);
    }

    private static TelegramChat? ReadChat(ApiChat chat) => chat.Type switch
    {
        "channel" => new TelegramChat(chat.Id, TelegramChatKind.Channel, chat.Title ?? string.Empty, chat.Username),
        "group" or "supergroup" => new TelegramChat(chat.Id, TelegramChatKind.Group, chat.Title ?? string.Empty, chat.Username),
        _ => null,
    };

    private static TelegramSender ReadSender(ApiMessage message) => message.SenderChat is { } chat
        ? new TelegramSender(TelegramSenderKind.Chat, chat.Id, chat.Title ?? string.Empty, chat.Username)
        : Person(message.From!);

    private static TelegramSender Person(ApiUser user) => new(
        TelegramSenderKind.Person,
        user.Id,
        string.IsNullOrEmpty(user.LastName) ? user.FirstName : $"{user.FirstName} {user.LastName}",
        user.Username);

    private static TelegramForward? ReadForward(ApiMessage message) => message.ForwardOrigin is { } origin
        ? new TelegramForward((origin.Chat ?? origin.SenderChat)?.Id, origin.MessageId, message.IsAutomaticForward)
        : null;

    private static TelegramMedia? ReadMedia(ApiMessage message)
    {
        // An animation comes with the same file as a document, for old clients.
        (string Kind, ApiFile? File)[] files =
        [
            ("photo", message.Photo?.MaxBy(size => (long)(size.Width ?? 0) * (size.Height ?? 0))),
            ("video", message.Video),
            ("animation", message.Animation),
            ("audio", message.Audio),
            ("voice", message.Voice),
            ("video_note", message.VideoNote),
            ("sticker", message.Sticker),
            ("document", message.Document),
        ];
        foreach (var (kind, file) in files)
        {
            if (file is not null)
            {
                return new TelegramMedia(kind, file.FileId, file.FileUniqueId)
                {
                    Size = file.FileSize,
                    MimeType = file.MimeType,
                    FileName = file.FileName,
                    Width = file.Width ?? file.Length,
                    Height = file.Height ?? file.Length,
                    DurationSeconds = file.Duration,
                    Spoiler = message.HasMediaSpoiler,
                };
            }
        }

        return null;
    }

    private static T Parse<T>(JsonElement json) =>
        json.Deserialize<T>(BotApiJson.Options) ?? throw new JsonException("null");

    private static Guid EventId(string kind, long updateId, long chatId, int messageId, DateTimeOffset at)
    {
        var name = FormattableString.Invariant($"{kind}:{updateId}:{chatId}:{messageId}:{at.ToUnixTimeSeconds()}");
        return new Guid(SHA256.HashData(Encoding.ASCII.GetBytes(name)).AsSpan(0, 16));
    }
}
