using Platform.Telegram.Contracts;

namespace Platform.Modules.Posts.Telegram;

/// <summary>How an import of a channel's history stands.</summary>
public enum TelegramImportStatus
{
    /// <summary>Pages are read and carried over, in the background.</summary>
    Running,

    /// <summary>The history is read to its start.</summary>
    Finished,

    /// <summary>Stopped before the start of the history: see <see cref="TelegramImport.StopReason"/>.</summary>
    Stopped,
}

/// <summary>Where an import reads the history from.</summary>
public enum TelegramImportSource
{
    /// <summary>The gateway reads it from Telegram (ADR-0241).</summary>
    Gateway,

    /// <summary>The author uploaded a Telegram Desktop export (E19-08, ADR-0253): the platform needs no access to Telegram.</summary>
    Archive,
}

/// <summary>Why an import stopped; starting it again goes on from where it stopped.</summary>
public enum TelegramImportStopReason
{
    /// <summary>The channel is no longer linked to the blog (ADR-0238).</summary>
    Unlinked,

    /// <summary>The gateway cannot see the channel: the bot is not its administrator.</summary>
    NoAccess,

    /// <summary>The gateway has no way to read history yet, or Telegram refused it.</summary>
    Unavailable,
}

/// <summary>What became of a post of the channel.</summary>
public enum TelegramImportOutcome
{
    Imported,
    Skipped,
    Failed,
}

/// <summary>Why a post of the channel was not carried over.</summary>
public enum TelegramImportReason
{
    /// <summary>A repost of another channel (FR-TG-3).</summary>
    Repost,

    /// <summary>The post with the one-time code of the link (ADR-0238).</summary>
    LinkCode,

    /// <summary>Nothing to carry: no text, no file, no poll.</summary>
    Empty,

    /// <summary>The post is on the platform already, carried by an earlier import or by the relay.</summary>
    AlreadyThere,

    /// <summary>The converted post does not pass the checks of a post.</summary>
    Invalid,

    /// <summary>The antispam or the vocabulary filter rejects the post (#232).</summary>
    Rejected,
}

/// <summary>
/// What the author chose to carry over (#660, FR-TG-2, FR-TG-3, ADR-0247): the posts from <paramref name="Since"/> on
/// (all of them when <c>null</c>), the files or only notes with links to the originals, the reposts of other
/// channels or not, and the comments of the discussion group under the posts or not (E19-15, ADR-0255).
/// </summary>
public sealed record TelegramImportChoices(
    DateTimeOffset? Since = null, bool CopyMedia = true, bool IncludeReposts = false, bool ImportComments = true)
{
    /// <summary>
    /// The whole history with its files and comments and without reposts: what an import carries when nothing is chosen.
    /// </summary>
    public static TelegramImportChoices Default { get; } = new();
}

/// <summary>
/// An import of a linked channel's history into its blog (E19-07, FR-TG-2, ADR-0241): one row per run, read from the
/// newest post back, page by page. A page waits in <see cref="PendingPage"/> until the copies of its files are finished,
/// then its posts are carried over in one change with the next request. A crash anywhere leaves a state the next pass
/// takes up again; the posts' unique source key keeps the result free of doubles.
/// </summary>
public sealed class TelegramImport
{
    private TelegramImport()
    {
    }

    public Guid Id { get; private set; }

    /// <summary>The author: the owner of the personal blog the channel is linked to.</summary>
    public Guid AccountId { get; private set; }

    public Guid BlogId { get; private set; }

    /// <summary>The channel as the link names it: the chat id in Telegram as a string.</summary>
    public string Channel { get; private set; } = string.Empty;

    public TelegramImportStatus Status { get; private set; }

    /// <summary>Where the pages come from: the gateway, or the messages of an uploaded export (<see cref="TelegramArchiveMessage"/>).</summary>
    public TelegramImportSource Source { get; private set; }

    /// <summary>Posts sent before this are not carried, and the import ends where they begin; <c>null</c> — all.</summary>
    public DateTimeOffset? Since { get; private set; }

    /// <summary>Whether the files are copied; without them the post says what was left and links the original.</summary>
    public bool CopyMedia { get; private set; } = true;

    /// <summary>Whether reposts of other channels are carried too (FR-TG-3: not by default).</summary>
    public bool IncludeReposts { get; private set; }

    /// <summary>
    /// Whether the comments under the carried posts are read from the discussion group (E19-15, ADR-0255); they are taken
    /// only while the channel's author keeps the guest comments on (ADR-0245).
    /// </summary>
    public bool ImportComments { get; private set; } = true;

    /// <summary>Why the gateway did not read the comments of some post; <c>null</c> while it read every one asked.</summary>
    public TelegramHistoryFailure? CommentsFailure { get; private set; }

    /// <summary>The choices the import was started with: a resumed import keeps them.</summary>
    public TelegramImportChoices Choices => new(Since, CopyMedia, IncludeReposts, ImportComments);

    public TelegramImportStopReason? StopReason { get; private set; }

    /// <summary>The next page is read before this number; <c>null</c> before the first page.</summary>
    public int? Cursor { get; private set; }

    /// <summary>The highest number seen: with <see cref="Cursor"/> it tells the progress.</summary>
    public int? Newest { get; private set; }

    /// <summary>The page request waiting for an answer; an answer to another one is stale.</summary>
    public Guid? RequestId { get; private set; }

    public DateTimeOffset? RequestedAt { get; private set; }

    /// <summary>The messages of the page read and waiting for their files, as JSON.</summary>
    public string? PendingPage { get; private set; }

    /// <summary>Where the page after <see cref="PendingPage"/> starts; <c>null</c> when it is the last one.</summary>
    public int? PendingNext { get; private set; }

    public DateTimeOffset? PendingSince { get; private set; }

    public DateTimeOffset StartedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public DateTimeOffset? FinishedAt { get; private set; }

    /// <summary>Two passes over one page race: the later save finds the row changed and its message is tried again.</summary>
    public int Revision { get; private set; }

    /// <summary>The channel's id in Telegram.</summary>
    public long ChannelId => long.Parse(Channel, System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The share of the history read, 0–100; <c>null</c> before the first page.</summary>
    public int? Progress => Status == TelegramImportStatus.Finished
        ? 100
        : Newest is { } newest && newest > 0 && Cursor is { } cursor
            ? Math.Clamp((int)((newest - cursor + 1L) * 100 / newest), 0, 99)
            : null;

    public static TelegramImport Start(
        Guid accountId, Guid blogId, string channel, TelegramImportChoices choices, DateTimeOffset now,
        TelegramImportSource source = TelegramImportSource.Gateway) => new()
        {
            Source = source,
            // The database keeps moments in UTC.
            Since = choices?.Since?.ToUniversalTime(),
            CopyMedia = choices?.CopyMedia ?? true,
            IncludeReposts = choices?.IncludeReposts ?? false,
            ImportComments = choices?.ImportComments ?? true,
            Id = Guid.CreateVersion7(now),
            AccountId = accountId,
            BlogId = blogId,
            Channel = channel,
            Status = TelegramImportStatus.Running,
            StartedAt = now,
            UpdatedAt = now,
        };

    /// <summary>Goes on after a stop, from where it stopped.</summary>
    public void Resume(DateTimeOffset now)
    {
        if (Status != TelegramImportStatus.Stopped)
        {
            return;
        }

        Status = TelegramImportStatus.Running;
        StopReason = null;
        RequestId = null;
        RequestedAt = null;
        Touch(now);
    }

    /// <summary>A new request for the next page.</summary>
    public Guid Request(DateTimeOffset now)
    {
        RequestId = Guid.CreateVersion7(now);
        RequestedAt = now;
        Touch(now);
        return RequestId.Value;
    }

    /// <summary>Whether the post, by its date, is in the chosen period.</summary>
    public bool InPeriod(DateTimeOffset sentAt) => Since is not { } since || sentAt >= since;

    /// <summary>The page is read: it waits for its files.</summary>
    public void Hold(string page, int newest, int? next, DateTimeOffset now)
    {
        PendingPage = page;
        PendingNext = next;
        PendingSince = now;
        Newest = Math.Max(Newest ?? 0, newest);
        RequestId = null;
        RequestedAt = null;
        Touch(now);
    }

    /// <summary>The held page waited too long: it is dropped and asked for again.</summary>
    public void Reread(DateTimeOffset now)
    {
        PendingPage = null;
        PendingNext = null;
        PendingSince = null;
        RequestId = Guid.CreateVersion7(now);
        RequestedAt = now;
        Touch(now);
    }

    /// <summary>The held page is carried over: the import moves past it or, after the last page, is finished.</summary>
    public void Advance(DateTimeOffset now)
    {
        var next = PendingNext;
        PendingPage = null;
        PendingNext = null;
        PendingSince = null;
        if (next is null)
        {
            Status = TelegramImportStatus.Finished;
            FinishedAt = now;
            Cursor = 1;
        }
        else
        {
            Cursor = next;
        }

        Touch(now);
    }

    /// <summary>The gateway did not read the comments of a post: the report says why; the posts go on.</summary>
    public void CommentsNotRead(TelegramHistoryFailure failure, DateTimeOffset now)
    {
        if (CommentsFailure == failure)
        {
            return;
        }

        CommentsFailure = failure;
        Touch(now);
    }

    public void Stop(TelegramImportStopReason reason, DateTimeOffset now)
    {
        Status = TelegramImportStatus.Stopped;
        StopReason = reason;
        RequestId = null;
        RequestedAt = null;
        Touch(now);
    }

    private void Touch(DateTimeOffset now)
    {
        UpdatedAt = now;
        Revision++;
    }
}

/// <summary>
/// What became of one post of the channel in an import: the report the author reads (FR-TG-2). One row per import and
/// post, so a page carried over twice counts its posts once.
/// </summary>
public sealed class TelegramImportItem
{
    private TelegramImportItem()
    {
    }

    public Guid ImportId { get; private set; }

    /// <summary>The number of the post in the channel (of the first part of an album).</summary>
    public int Message { get; private set; }

    public TelegramImportOutcome Outcome { get; private set; }

    public TelegramImportReason? Reason { get; private set; }

    /// <summary>The carried-over post.</summary>
    public Guid? PostId { get; private set; }

    /// <summary>The original in Telegram.</summary>
    public string? Url { get; private set; }

    public DateTimeOffset At { get; private set; }

    public static TelegramImportItem Of(
        Guid importId, int message, TelegramImportOutcome outcome, TelegramImportReason? reason, Guid? postId, Uri? url,
        DateTimeOffset now) => new()
        {
            ImportId = importId,
            Message = message,
            Outcome = outcome,
            Reason = reason,
            PostId = postId,
            Url = url?.AbsoluteUri,
            At = now,
        };
}

/// <summary>
/// A message of an uploaded Telegram Desktop export (E19-08, ADR-0253), as the gateway would describe it, its files already
/// in the inbox: the pages of an archive import are read from these rows instead of the gateway. They go when the import
/// is finished, or with the import.
/// </summary>
public sealed class TelegramArchiveMessage
{
    private TelegramArchiveMessage()
    {
    }

    public Guid ImportId { get; private set; }

    public int Message { get; private set; }

    /// <summary>The message (<c>TelegramMessageReceived</c>) as JSON.</summary>
    public string Body { get; private set; } = string.Empty;

    public static TelegramArchiveMessage Of(Guid importId, int message, string body) =>
        new() { ImportId = importId, Message = message, Body = body };
}
