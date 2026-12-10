using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Platform.Messaging;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Editor.Contracts;
using Platform.Modules.Media.Contracts;
using Platform.Modules.Moderation.Contracts;
using Platform.Modules.Polls.Contracts;
using Platform.Modules.Posts.Contracts;
using Platform.Telegram.Contracts;
using Platform.Telegram.Conversion;

namespace Platform.Modules.Posts.Telegram;

/// <summary>
/// The rules of an import that need no database: how the messages of a page make posts and which posts are not carried.
/// </summary>
public static class TelegramImportRules
{
    /// <summary>The messages asked for in one page.</summary>
    public const int PageSize = 50;

    /// <summary>The comments asked for in one page (ADR-0255): the most the gateway gives at once.</summary>
    public const int CommentsPageSize = 100;

    /// <summary>A page request without an answer for this long is sent again: the gateway may have lost it.</summary>
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromMinutes(15);

    /// <summary>A page waiting for its files this long asks for them again: an event may have been lost.</summary>
    public static readonly TimeSpan CopyTimeout = TimeSpan.FromMinutes(15);

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// The posts of a page, oldest first: an album is one post of all its parts, any other message a post of its own.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<TelegramMessageReceived>> Posts(IEnumerable<TelegramMessageReceived> messages) =>
        [.. messages
            .GroupBy(m => m.AlbumId is { } album ? $"a:{album}" : $"m:{m.MessageId.ToString(CultureInfo.InvariantCulture)}", StringComparer.Ordinal)
            .Select(g => (IReadOnlyList<TelegramMessageReceived>)[.. g.OrderBy(m => m.MessageId)])
            .OrderBy(g => g[0].MessageId)];

    /// <summary>
    /// The posts of an answer to carry over now and where the next page starts. While pages follow, an album at the old
    /// end of the page may go on in the next one: it is left to that page, which is read from just above it.
    /// </summary>
    public static (IReadOnlyList<IReadOnlyList<TelegramMessageReceived>> Posts, int? Next) Page(
        IReadOnlyList<TelegramMessageReceived> messages, int? next)
    {
        var posts = Posts(messages);
        if (next is not null && posts.Count > 1 && posts[0][0].AlbumId is not null)
        {
            return (posts.Skip(1).ToList(), posts[0][^1].MessageId + 1);
        }

        return (posts, next);
    }

    /// <summary>
    /// The posts of a page in the chosen period and where the next page starts. Pages go from the newest post back, so
    /// the first post sent before the period ends the import: nothing older is read.
    /// </summary>
    public static (IReadOnlyList<IReadOnlyList<TelegramMessageReceived>> Posts, int? Next) InPeriod(
        IReadOnlyList<IReadOnlyList<TelegramMessageReceived>> posts, int? next, DateTimeOffset? since)
    {
        ArgumentNullException.ThrowIfNull(posts);
        if (since is not { } from)
        {
            return (posts, next);
        }

        var kept = posts.Where(p => p[0].SentAt >= from).ToList();
        return kept.Count < posts.Count ? (kept, null) : (posts, next);
    }

    /// <summary>Why the post is not carried over by its kind; <c>null</c> when it is.</summary>
    public static TelegramImportReason? Skipped(
        IReadOnlyList<TelegramMessageReceived> post, string channel, bool includeReposts = false)
    {
        ArgumentNullException.ThrowIfNull(post);
        if (!includeReposts && post.Any(m => m.Forward is { Automatic: false } forward
            && forward.ChatId?.ToString(CultureInfo.InvariantCulture) != channel))
        {
            return TelegramImportReason.Repost;
        }

        if (post.All(m => m is { Media: null, Poll: null, RichMessage: null, OtherContent.Count: 0 }))
        {
            var text = string.Join('\n', post.Select(m => m.Text));
            if (string.IsNullOrWhiteSpace(text))
            {
                return TelegramImportReason.Empty;
            }

            if (ChannelLinkCodes.IsOnlyCodes(text))
            {
                return TelegramImportReason.LinkCode;
            }
        }

        return null;
    }

    public static string Serialize(IEnumerable<TelegramMessageReceived> messages) => JsonSerializer.Serialize(messages.ToList(), _json);

    public static IReadOnlyList<TelegramMessageReceived> Deserialize(string page) =>
        JsonSerializer.Deserialize<List<TelegramMessageReceived>>(page, _json) ?? [];

    /// <summary>One message of an export as it is kept (<see cref="TelegramArchiveMessage"/>).</summary>
    public static string SerializeOne(TelegramMessageReceived message) => JsonSerializer.Serialize(message, _json);

    public static TelegramMessageReceived DeserializeOne(string message) =>
        JsonSerializer.Deserialize<TelegramMessageReceived>(message, _json)!;

    /// <summary>The files the gateway is asked to copy for the post, as the Media module names them.</summary>
    public static IReadOnlyList<TelegramMediaFile> Files(IEnumerable<TelegramMessageReceived> parts) =>
        [.. TelegramPostConverter.MediaToStore(parts).Select(m => new TelegramMediaFile(m.Kind, m.FileId, m.FileUniqueId, m.Size, m.FileName))];
}

/// <summary>
/// The import of a channel's history in the workers (E19-07, FR-TG-2, ADR-0241): the pages the gateway answers, the
/// files they wait for and the posts they become. Each step is one change of the database with the messages it sends,
/// inside the module's consumers; <see cref="SweepAsync"/> takes up what a lost message or a crash left, and talks only
/// to the gateway.
/// </summary>
public sealed class TelegramImports(
    PostsDbContext db,
    IBlogChannels channels,
    ITelegramGateway gateway,
    ITelegramMediaCopies copies,
    IBlockDocumentValidator validator,
    IPostPolls polls,
    IModuleOutbox<PostsDbContext> publish,
    ISpamCheck spam,
    FeedPageCache feed,
    IBus bus,
    TimeProvider time)
{
    // The imports whose next page is asked for once their change is saved: an answer must find the request.
    private readonly List<TelegramImport> _asking = [];

    // The comments asked for once the change is saved: the posts of the channel they are under (ADR-0255).
    private readonly List<ReadTelegramComments> _askingComments = [];

    // The archive imports finished in the change: their messages go once it is saved.
    private readonly List<Guid> _finishedArchives = [];

    /// <summary>
    /// A page of an uploaded export is asked for (ADR-0253): it is read from the kept messages, from the newest back, and
    /// goes on exactly as a page the gateway answered.
    /// </summary>
    public async Task ReadArchiveAsync(ReadTelegramArchivePage command, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command);
        var import = await db.TelegramImports.AsNoTracking().SingleOrDefaultAsync(
            i => i.RequestId == command.RequestId && i.Status == TelegramImportStatus.Running && i.Source == TelegramImportSource.Archive,
            ct);
        if (import is null)
        {
            return;
        }

        var query = db.TelegramArchiveMessages.AsNoTracking().Where(m => m.ImportId == import.Id);
        if (import.Cursor is { } before)
        {
            query = query.Where(m => m.Message < before);
        }

        var rows = await query.OrderByDescending(m => m.Message).Take(TelegramImportRules.PageSize + 1).ToListAsync(ct);
        var page = rows.Take(TelegramImportRules.PageSize).ToList();
        int? next = rows.Count > TelegramImportRules.PageSize ? page[^1].Message : null;
        await ReadAsync(
            new TelegramHistoryRead(
                command.RequestId, import.ChannelId, [.. page.Select(r => TelegramImportRules.DeserializeOne(r.Body))], next),
            ct);
    }

    /// <summary>A page answered: it waits for its files, or is carried over at once when it has none.</summary>
    public async Task ReadAsync(TelegramHistoryRead answer, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(answer);
        var import = await db.TelegramImports.SingleOrDefaultAsync(
            i => i.RequestId == answer.RequestId && i.Status == TelegramImportStatus.Running, ct);
        if (import is null)
        {
            return;
        }

        var now = time.GetUtcNow();
        if (!await LinkedAsync(import, ct))
        {
            import.Stop(TelegramImportStopReason.Unlinked, now);
            await db.SaveChangesAsync(ct);
            return;
        }

        var messages = answer.Messages.Where(m => m.Chat.Id == answer.ChannelId).ToList();
        var (paged, more) = TelegramImportRules.Page(messages, answer.NextBeforeMessageId);
        var (posts, next) = TelegramImportRules.InPeriod(paged, more, import.Since);
        var newest = messages.Count == 0 ? 0 : messages.Max(m => m.MessageId);
        import.Hold(TelegramImportRules.Serialize(posts.SelectMany(p => p)), newest, next, now);
        List<TelegramMediaFile> files = import.CopyMedia
            ? [.. (await ToCarryAsync(import, posts, ct)).SelectMany(TelegramImportRules.Files)]
            : [];
        if (files.Count > 0)
        {
            await publish.Publish(new CopyTelegramMedia(import.AccountId, files), ct);
        }
        else
        {
            await CarryAsync(import, now, ct);
        }

        await SaveAsync(ct);
        await feed.InvalidateAsync(ct);
    }

    /// <summary>The gateway cannot read the history: the import stops with the reason and may be started again.</summary>
    public async Task NotReadAsync(TelegramHistoryNotRead answer, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(answer);
        var import = await db.TelegramImports.SingleOrDefaultAsync(
            i => i.RequestId == answer.RequestId && i.Status == TelegramImportStatus.Running, ct);
        if (import is null)
        {
            return;
        }

        import.Stop(
            answer.Failure == TelegramHistoryFailure.NoAccess ? TelegramImportStopReason.NoAccess : TelegramImportStopReason.Unavailable,
            time.GetUtcNow());
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// The gateway did not read the comments of a post (ADR-0255): the import notes why — with the Bot API it cannot read
    /// any — and its posts go on without them.
    /// </summary>
    public async Task CommentsNotReadAsync(TelegramCommentsNotRead answer, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(answer);
        var import = await db.TelegramImports.SingleOrDefaultAsync(i => i.Id == answer.RequestId, ct);
        if (import is null || import.CommentsFailure == answer.Failure)
        {
            return;
        }

        import.CommentsNotRead(answer.Failure, time.GetUtcNow());
        await db.SaveChangesAsync(ct);
    }

    /// <summary>A file of the owner is copied or refused: the pages of the owner that waited for it may go on.</summary>
    public async Task CopiedAsync(Guid ownerAccountId, CancellationToken ct)
    {
        var waiting = await db.TelegramImports
            .Where(i => i.AccountId == ownerAccountId && i.Status == TelegramImportStatus.Running && i.PendingPage != null)
            .ToListAsync(ct);
        var now = time.GetUtcNow();
        var moved = false;
        foreach (var import in waiting)
        {
            moved |= await CarryAsync(import, now, ct);
        }

        if (moved)
        {
            await SaveAsync(ct);
            await feed.InvalidateAsync(ct);
        }
    }

    /// <summary>
    /// One pass over the running imports: a new one asks for its first page, a request without an answer is sent again,
    /// a page that waited too long for its files is read again — its answer asks for the files again, and a finished copy
    /// tells its end again. This is how an import resumes after a crash.
    /// </summary>
    public async Task SweepAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var requestBefore = now - TelegramImportRules.RequestTimeout;
        var copyBefore = now - TelegramImportRules.CopyTimeout;
        var due = await db.TelegramImports
            .Where(i => i.Status == TelegramImportStatus.Running
                && ((i.PendingPage == null && (i.RequestedAt == null || i.RequestedAt < requestBefore))
                    || (i.PendingPage != null && i.PendingSince < copyBefore)))
            .OrderBy(i => i.UpdatedAt)
            .Take(100)
            .ToListAsync(ct);
        foreach (var import in due)
        {
            if (import.PendingPage is null)
            {
                if (!await LinkedAsync(import, ct))
                {
                    import.Stop(TelegramImportStopReason.Unlinked, now);
                    await db.SaveChangesAsync(ct);
                    continue;
                }

                import.Request(now);
                _asking.Add(import);
                await SaveAsync(ct);
                continue;
            }

            import.Reread(now);
            _asking.Add(import);
            await SaveAsync(ct);
        }
    }

    // Saves the change, then asks for the pages it requested.
    private async Task SaveAsync(CancellationToken ct)
    {
        await db.SaveChangesAsync(ct);
        foreach (var import in _asking)
        {
            if (import.Source == TelegramImportSource.Archive)
            {
                // The pages of an export are read by the module itself (ADR-0253): no gateway, no Telegram.
                await bus.Publish(new ReadTelegramArchivePage(import.RequestId!.Value), ct);
                continue;
            }

            await gateway.ReadHistoryAsync(
                new ReadTelegramHistory(import.RequestId!.Value, import.ChannelId, import.Cursor, TelegramImportRules.PageSize), ct);
        }

        _asking.Clear();
        foreach (var command in _askingComments)
        {
            await gateway.ReadCommentsAsync(command, ct);
        }

        _askingComments.Clear();
        foreach (var finished in _finishedArchives)
        {
            await db.TelegramArchiveMessages.Where(m => m.ImportId == finished).ExecuteDeleteAsync(ct);
        }

        _finishedArchives.Clear();
    }

    private async Task<bool> LinkedAsync(TelegramImport import, CancellationToken ct) =>
        await channels.BlogOfAsync(import.Channel, ct) == import.BlogId;

    // The posts of the page that are to become posts: not skipped by their kind, not on the platform already and not
    // a proposal the author skipped (ADR-0243).
    private async Task<IReadOnlyList<IReadOnlyList<TelegramMessageReceived>>> ToCarryAsync(
        TelegramImport import, IReadOnlyList<IReadOnlyList<TelegramMessageReceived>> posts, CancellationToken ct)
    {
        var keys = posts.Select(p => Key(p)).ToList();
        var there = await db.Posts
            .Where(p => p.SourceChannel == import.Channel && keys.Contains(p.SourceMessage!))
            .Select(p => p.SourceMessage!)
            .ToListAsync(ct);
        var messages = posts.Select(p => p[0].MessageId).ToList();
        var declined = await db.TelegramRelays
            .Where(r => r.Channel == import.Channel && messages.Contains(r.Message)
                && r.Reason == TelegramRelayReason.Declined)
            .Select(r => r.Message)
            .ToListAsync(ct);
        there.AddRange(declined.Select(m => m.ToString(CultureInfo.InvariantCulture)));
        return [.. posts.Where(p => TelegramImportRules.Skipped(p, import.Channel, import.IncludeReposts) is null && !there.Contains(Key(p)))];
    }

    // Carries the held page over when every file it waits for is finished; false while some are not.
    private async Task<bool> CarryAsync(TelegramImport import, DateTimeOffset now, CancellationToken ct)
    {
        if (import.PendingPage is not { } page)
        {
            return false;
        }

        var posts = TelegramImportRules.Posts(TelegramImportRules.Deserialize(page));
        var carried = await ToCarryAsync(import, posts, ct);
        // Without the files the converter leaves a note with the link to the original in their place.
        List<string> wanted = import.CopyMedia
            ? [.. carried.SelectMany(TelegramPostConverter.MediaToStore).Select(m => m.FileUniqueId).Distinct(StringComparer.Ordinal)]
            : [];
        var stored = new Dictionary<string, TelegramStoredMedia>(StringComparer.Ordinal);
        if (wanted.Count > 0)
        {
            var found = await copies.FindAsync(import.AccountId, wanted, ct);
            if (found.Count < wanted.Count || found.Any(c => !c.Finished))
            {
                return false;
            }

            foreach (var copy in found.Where(c => c.MediaFileId is not null))
            {
                stored[copy.FileUniqueId] = new TelegramStoredMedia(copy.MediaFileId!.Value, copy.Size ?? 0);
            }
        }

        var numbers = posts.Select(p => p[0].MessageId).ToList();
        var noted = (await db.TelegramImportItems
            .Where(i => i.ImportId == import.Id && numbers.Contains(i.Message))
            .Select(i => i.Message)
            .ToListAsync(ct)).ToHashSet();
        var items = new List<TelegramImportItem>();
        foreach (var post in posts.Where(p => !noted.Contains(p[0].MessageId)))
        {
            items.Add(await CarryPostAsync(import, post, carried.Contains(post), stored, now, ct));
        }

        db.TelegramImportItems.AddRange(items);
        await AskCommentsAsync(import, items, ct);

        import.Advance(now);
        if (import.Status == TelegramImportStatus.Running)
        {
            import.Request(now);
            _asking.Add(import);
        }
        else if (import.Source == TelegramImportSource.Archive)
        {
            _finishedArchives.Add(import.Id);
        }

        return true;
    }

    // The comments under the posts of the page that are on the platform — carried now or before, by an import or the
    // relay (comments the relay dropped before the post came or before they were turned on come back so) — are read
    // from the discussion group when the import takes them and the channel's author keeps the guest comments on
    // (ADR-0245, ADR-0255). The Comments module reads the further pages and carries them; the request names the import.
    private async Task AskCommentsAsync(TelegramImport import, IReadOnlyList<TelegramImportItem> items, CancellationToken ct)
    {
        var there = items
            .Where(i => i.Outcome == TelegramImportOutcome.Imported || i.Reason == TelegramImportReason.AlreadyThere)
            .Select(i => i.Message)
            .ToList();
        if (!import.ImportComments || there.Count == 0 || !await channels.TakesGuestCommentsAsync(import.Channel, ct))
        {
            return;
        }

        _askingComments.AddRange(there.Select(message =>
            new ReadTelegramComments(import.Id, import.ChannelId, message, null, TelegramImportRules.CommentsPageSize)));
    }

    private async Task<TelegramImportItem> CarryPostAsync(
        TelegramImport import,
        IReadOnlyList<TelegramMessageReceived> parts,
        bool carry,
        IReadOnlyDictionary<string, TelegramStoredMedia> stored,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var first = parts[0];
        var url = TelegramLinks.Message(first.Chat, first.MessageId);
        if (!carry)
        {
            return TelegramImportItem.Of(
                import.Id, first.MessageId, TelegramImportOutcome.Skipped,
                TelegramImportRules.Skipped(parts, import.Channel, import.IncludeReposts) ?? TelegramImportReason.AlreadyThere, null, url, now);
        }

        var content = TelegramPostConverter.Convert(parts, stored);
        var result = validator.Validate(JsonSerializer.SerializeToElement(content.Document));
        var body = result.IsValid ? result.Document!.ToJsonString() : null;
        if (body is null || PostChecks.Problems(content.Title, body, validator).Count > 0)
        {
            return Failed();
        }

        // The polls are saved under the post first (ADR-0146).
        var id = Guid.CreateVersion7(now);
        var document = JsonNode.Parse(body)!.AsObject();
        if ((await PostPollBlocks.SaveAsync(document, id, import.AccountId, polls, ct)).Count > 0)
        {
            return Failed();
        }

        var post = Post.CreateImported(
            id, import.AccountId, import.BlogId, content.Title, document.ToJsonString(),
            new PostSource(import.Channel, Key(parts), url, first.SentAt), now);
        // The filters of the platform apply to a carried-over post as to any other (content-policy, #232): the antispam
        // lists and the vocabulary filter, last before the save. A rejected post is not carried; one held for a moderator
        // is carried out of the feeds until approved. Repeats are not counted in an archive, and the premoderation of a
        // new account's first posts is not applied (an open question to the owner, ADR-0241).
        var verdict = await spam.CheckAsync(PostSpam.Request(post) with { ChecksRepeats = false }, ct);
        if (verdict.IsRejected)
        {
            return TelegramImportItem.Of(
                import.Id, first.MessageId, TelegramImportOutcome.Failed, TelegramImportReason.Rejected, null, url, now);
        }

        post.PublishImported(now);
        db.Posts.Add(post);
        // Its edits in the channel follow it (E19-11, ADR-0254).
        db.TelegramPostSyncs.Add(TelegramPostSync.Track(post, import.Channel, parts, now));
        await PostVersions.RecordAsync(db, post, PostVersionKind.Published, now, ct: ct);
        // Search finds it (ADR-0094); no one is notified: the post is old news (FR-TG-2).
        await publish.Publish(new PostChanged(post.Id, post.UpdatedAt), ct);
        return TelegramImportItem.Of(import.Id, first.MessageId, TelegramImportOutcome.Imported, null, post.Id, url, now);

        TelegramImportItem Failed() => TelegramImportItem.Of(
            import.Id, first.MessageId, TelegramImportOutcome.Failed, TelegramImportReason.Invalid, null, url, now);
    }

    private static string Key(IReadOnlyList<TelegramMessageReceived> post) =>
        post[0].MessageId.ToString(CultureInfo.InvariantCulture);
}
