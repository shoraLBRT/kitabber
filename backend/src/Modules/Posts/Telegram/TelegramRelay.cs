using System.Text;
using System.Text.RegularExpressions;
using Platform.Modules.Blogs.Contracts;
using Platform.Telegram.Contracts;

namespace Platform.Modules.Posts.Telegram;

/// <summary>Where a new post of a channel is on its way to the platform (ADR-0242).</summary>
public enum TelegramRelayStatus
{
    /// <summary>The parts of an album are still arriving; the post goes on after <see cref="TelegramRelayRules.AlbumWindow"/>.</summary>
    Collecting,

    /// <summary>The post waits for the copies of its files (ADR-0240).</summary>
    Copying,

    /// <summary>The post is published on the platform.</summary>
    Published,

    /// <summary>The post is the author's draft, offered to publish, edit or skip (FR-TG-4, ADR-0243).</summary>
    Proposed,

    /// <summary>The post is not carried over: see <see cref="TelegramRelay.Reason"/>.</summary>
    Skipped,

    /// <summary>The post does not make a valid post of the platform.</summary>
    Failed,
}

/// <summary>Why a new post of a channel was not published as it came.</summary>
public enum TelegramRelayReason
{
    /// <summary>A repost of another channel.</summary>
    Repost,

    /// <summary>The post is only the code of the link (ADR-0238).</summary>
    LinkCode,

    /// <summary>Nothing to carry: no text, no media, no poll.</summary>
    Empty,

    /// <summary>A post of the platform already comes from this message: the history import carried it, for example.</summary>
    AlreadyThere,

    /// <summary>The converted post does not pass the checks of the platform.</summary>
    Invalid,

    /// <summary>The author may not publish now (ADR-0171): the post waits as a proposal instead.</summary>
    Restricted,

    /// <summary>The antispam rejected the post (ADR-0172): the post waits as a proposal instead.</summary>
    Rejected,

    /// <summary>
    /// The author skipped the proposal (ADR-0243): its draft is deleted, and neither the relay nor the history import
    /// brings the post back.
    /// </summary>
    Declined,

    /// <summary>The post does not pass the channel's filter: its hashtag, kind or length (FR-TG-7, ADR-0249).</summary>
    Filtered,
}

/// <summary>
/// A new post of a linked channel on its way to the platform (E19-09, FR-TG-4, ADR-0242): one row per post of the channel
/// — an album is one post of all its parts. The row keeps the messages until the post is made, then what became of it.
/// </summary>
public sealed class TelegramRelay
{
    private TelegramRelay()
    {
    }

    public Guid Id { get; private set; }

    /// <summary>The channel as the link names it: the chat id in Telegram as a string.</summary>
    public string Channel { get; private set; } = string.Empty;

    /// <summary>The number of the post's first message: the source key of the post it becomes.</summary>
    public int Message { get; private set; }

    /// <summary>The album the parts belong to; <c>null</c> for a single message.</summary>
    public string? AlbumId { get; private set; }

    public Guid BlogId { get; private set; }

    /// <summary>The author: the owner of the blog the channel is linked to.</summary>
    public Guid AccountId { get; private set; }

    /// <summary>The mode the post came under: a later change of the setting does not touch it.</summary>
    public ChannelRelayMode Mode { get; private set; }

    /// <summary>The messages of the post as JSON, until it is made.</summary>
    public string? Parts { get; private set; }

    public TelegramRelayStatus Status { get; private set; }

    public TelegramRelayReason? Reason { get; private set; }

    /// <summary>The post it became: published or the proposed draft.</summary>
    public Guid? PostId { get; private set; }

    public DateTimeOffset ReceivedAt { get; private set; }

    /// <summary>When the next pass takes the row up: the end of the album window or of the wait for the files.</summary>
    public DateTimeOffset? DueAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>Two parts of one album, or a message and a pass, race: the later save is tried again.</summary>
    public int Revision { get; private set; }

    /// <summary>The first message of a post; an album waits for its other parts.</summary>
    public static TelegramRelay Receive(string channel, ChannelRelay relay, TelegramMessageReceived message, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(relay);
        ArgumentNullException.ThrowIfNull(message);
        return new TelegramRelay
        {
            Id = Guid.CreateVersion7(now),
            Channel = channel,
            Message = message.MessageId,
            AlbumId = message.AlbumId,
            BlogId = relay.BlogId,
            AccountId = relay.OwnerAccountId,
            Mode = relay.Mode,
            Parts = TelegramImportRules.Serialize([message]),
            Status = TelegramRelayStatus.Collecting,
            ReceivedAt = now,
            DueAt = message.AlbumId is null ? now : now + TelegramRelayRules.AlbumWindow,
            UpdatedAt = now,
        };
    }

    public IReadOnlyList<TelegramMessageReceived> Messages =>
        Parts is { } parts ? [.. TelegramImportRules.Deserialize(parts).OrderBy(m => m.MessageId)] : [];

    /// <summary>Another part of the album; a part delivered twice is kept once. <c>false</c> when the album has moved on.</summary>
    public bool Add(TelegramMessageReceived message, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (Status != TelegramRelayStatus.Collecting)
        {
            return false;
        }

        var messages = Messages.Where(m => m.MessageId != message.MessageId).Append(message).ToList();
        Parts = TelegramImportRules.Serialize(messages.OrderBy(m => m.MessageId));
        Message = messages.Min(m => m.MessageId);
        DueAt = now + TelegramRelayRules.AlbumWindow;
        Touch(now);
        return true;
    }

    /// <summary>
    /// A newer version of one of the messages of a post still on its way (E19-11, ADR-0254); <c>false</c> when the message
    /// is not one of its parts or the version is not newer.
    /// </summary>
    public bool Revise(TelegramMessageReceived message, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(message);
        var messages = Messages;
        if (messages.FirstOrDefault(m => m.MessageId == message.MessageId) is not { } seen
            || !message.Supersedes(seen.RevisedAt, seen.UpdateId))
        {
            return false;
        }

        Parts = TelegramImportRules.Serialize(
            messages.Where(m => m.MessageId != message.MessageId).Append(message).OrderBy(m => m.MessageId));
        Touch(now);
        return true;
    }

    /// <summary>The post asked for its files; the next pass asks again if they are not there by then.</summary>
    public void WaitForFiles(DateTimeOffset now)
    {
        Status = TelegramRelayStatus.Copying;
        DueAt = now + TelegramRelayRules.CopyTimeout;
        Touch(now);
    }

    public void Published(Guid postId, DateTimeOffset now) => Finish(TelegramRelayStatus.Published, null, postId, now);

    public void Proposed(Guid postId, TelegramRelayReason? reason, DateTimeOffset now) =>
        Finish(TelegramRelayStatus.Proposed, reason, postId, now);

    /// <summary>The author skipped the proposal (ADR-0243): the row keeps the draft it made, deleted now.</summary>
    public void Declined(DateTimeOffset now) =>
        Finish(TelegramRelayStatus.Skipped, TelegramRelayReason.Declined, PostId, now);

    public void Skipped(TelegramRelayReason reason, DateTimeOffset now) => Finish(TelegramRelayStatus.Skipped, reason, null, now);

    public void Failed(DateTimeOffset now) => Finish(TelegramRelayStatus.Failed, TelegramRelayReason.Invalid, null, now);

    private void Finish(TelegramRelayStatus status, TelegramRelayReason? reason, Guid? postId, DateTimeOffset now)
    {
        Status = status;
        Reason = reason;
        PostId = postId;
        Parts = null;
        DueAt = null;
        Touch(now);
    }

    private void Touch(DateTimeOffset now)
    {
        UpdatedAt = now;
        Revision++;
    }
}

/// <summary>The rules of the relay that need no database (ADR-0242).</summary>
public static partial class TelegramRelayRules
{
    /// <summary>
    /// How long an album waits for its next part: the parts come as separate updates a moment apart, and the post is made
    /// of all of them.
    /// </summary>
    public static readonly TimeSpan AlbumWindow = TimeSpan.FromSeconds(5);

    /// <summary>A post waiting for its files this long asks for them again: an event may have been lost.</summary>
    public static readonly TimeSpan CopyTimeout = TimeSpan.FromMinutes(15);

    /// <summary>
    /// Whether a message of the gateway is a new post of a channel: an edit, a message of a group and a forwarded copy
    /// of the discussion group are not.
    /// </summary>
    public static bool IsNewChannelPost(TelegramMessageReceived message)
    {
        ArgumentNullException.ThrowIfNull(message);
        return message.Chat.Kind == TelegramChatKind.Channel && message.EditedAt is null;
    }

    /// <summary>Why the post is not carried over by its kind, as the import decides it (ADR-0241); <c>null</c> when it is.</summary>
    public static TelegramRelayReason? Skipped(IReadOnlyList<TelegramMessageReceived> post, string channel) =>
        TelegramImportRules.Skipped(post, channel) switch
        {
            null => null,
            TelegramImportReason.Repost => TelegramRelayReason.Repost,
            TelegramImportReason.LinkCode => TelegramRelayReason.LinkCode,
            TelegramImportReason.Empty => TelegramRelayReason.Empty,
            TelegramImportReason.AlreadyThere => TelegramRelayReason.AlreadyThere,
            _ => TelegramRelayReason.Invalid,
        };

    /// <summary>
    /// Whether the post passes the channel's filter (FR-TG-7, ADR-0249): it has the hashtag, is of a kind the filter lets
    /// through, and its text — the text and captions of its messages and the text of its block markup — is long enough.
    /// </summary>
    public static bool Passes(IReadOnlyList<TelegramMessageReceived> post, ChannelFilter filter)
    {
        ArgumentNullException.ThrowIfNull(post);
        ArgumentNullException.ThrowIfNull(filter);
        if (!filter.Kinds.HasFlag(KindOf(post)))
        {
            return false;
        }

        var text = TextOf(post);
        return text.Length >= filter.MinLength
            && (filter.Hashtag is not { } tag
                || HashtagPattern().Matches(text).Any(m => string.Equals(m.Groups[1].Value, tag, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>
    /// The kind of the post for the filter: a poll, else a video if any part has one, else a photo, else a file, else text.
    /// </summary>
    public static ChannelContentKinds KindOf(IReadOnlyList<TelegramMessageReceived> post)
    {
        ArgumentNullException.ThrowIfNull(post);
        var media = post.Select(m => m.Media?.Kind).OfType<string>().ToList();
        return post.Any(m => m.Poll is not null) ? ChannelContentKinds.Poll
            : media.Any(k => k is "video" or "animation" or "video_note") ? ChannelContentKinds.Video
            : media.Any(k => k == "photo") ? ChannelContentKinds.Photo
            : media.Count > 0 ? ChannelContentKinds.File
            : ChannelContentKinds.Text;
    }

    /// <summary>The visible text of the post, trimmed: what the filter's length and hashtag look at.</summary>
    public static string TextOf(IReadOnlyList<TelegramMessageReceived> post)
    {
        ArgumentNullException.ThrowIfNull(post);
        var text = new StringBuilder();
        foreach (var message in post)
        {
            Append(text, message.Text);
            foreach (var block in message.RichMessage?.Blocks ?? [])
            {
                Append(text, block);
            }
        }

        return text.ToString().Trim();
    }

    private static void Append(StringBuilder text, TelegramRichBlock block)
    {
        Append(text, block.Text?.Text);
        Append(text, block.Caption?.Text);
        foreach (var inner in block.Blocks.Concat(block.Items.SelectMany(i => i.Blocks)))
        {
            Append(text, inner);
        }

        foreach (var cell in block.Rows.SelectMany(r => r))
        {
            Append(text, cell.Text.Text);
        }
    }

    private static void Append(StringBuilder text, string? part)
    {
        if (!string.IsNullOrWhiteSpace(part))
        {
            text.Append(text.Length > 0 ? "\n" : string.Empty).Append(part.Trim());
        }
    }

    // A hashtag as Telegram marks it: # and letters, digits or _, not inside a word.
    [GeneratedRegex(@"(?<![\p{L}\p{N}_])#([\p{L}\p{N}_]+)")]
    private static partial Regex HashtagPattern();
}

/// <summary>
/// The pass of the workers nudges a relay whose time has come (the end of an album's window, a long wait for files): the
/// post goes on inside the module's consumer, whose outbox carries its events (ADR-0242). A lost nudge is sent again by
/// the next pass; a nudge for a relay that moved on changes nothing.
/// </summary>
public sealed record TelegramRelayDue(Guid RelayId);
