using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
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
/// The relay of a linked channel's new posts in the workers (E19-09, FR-TG-4, ADR-0242): by the channel's mode a new post
/// becomes a post of the platform, published through the checks of any publication, a proposal — the author's draft —
/// or nothing. An album waits for its parts and a post for the copies of its files, as the import's pages do (ADR-0241).
/// Each step is one change of the database with its events, inside the module's consumers; <see cref="DueAsync"/> is
/// what the pass of the workers nudges.
/// </summary>
public sealed class TelegramRelays(
    PostsDbContext db,
    IBlogChannels channels,
    ITelegramMediaCopies copies,
    IBlockDocumentValidator validator,
    IPostPolls polls,
    ISpamCheck spam,
    IAccountRestrictions restrictions,
    IModuleOutbox<PostsDbContext> publish,
    FeedPageCache feed,
    TelegramEdits edits,
    TimeProvider time)
{
    /// <summary>
    /// A message of the gateway: a new post of a linked channel whose relay is on starts on its way; an album's part
    /// joins the post of its album. Anything else — an edit, a group, an unlinked channel, the mode «выключено» — changes
    /// nothing.
    /// </summary>
    public async Task ReceiveAsync(TelegramMessageReceived message, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (message.Chat.Kind == TelegramChatKind.Channel && message.EditedAt is not null)
        {
            await ReviseAsync(message, ct);
            return;
        }

        if (!TelegramRelayRules.IsNewChannelPost(message))
        {
            return;
        }

        var channel = message.Chat.Id.ToString(CultureInfo.InvariantCulture);

        // The bot's own announcement of a platform's post (FR-TG-8, ADR-0257) never comes back as a new post.
        if (await db.TelegramAnnouncements.AnyAsync(a => a.Channel == channel && a.MessageId == message.MessageId, ct))
        {
            return;
        }

        var relay = await channels.RelayOfAsync(channel, ct);
        if (relay is null || relay.Mode == ChannelRelayMode.Off)
        {
            return;
        }

        var now = time.GetUtcNow();
        if (message.AlbumId is { } album
            && await db.TelegramRelays.SingleOrDefaultAsync(r => r.Channel == channel && r.AlbumId == album, ct) is { } collecting)
        {
            // A part that came after the album moved on is left out: the post is made already.
            if (collecting.Add(message, now))
            {
                await db.SaveChangesAsync(ct);
            }

            return;
        }

        if (await db.TelegramRelays.AnyAsync(r => r.Channel == channel && r.Message == message.MessageId, ct))
        {
            return;
        }

        var row = TelegramRelay.Receive(channel, relay, message, now);
        db.TelegramRelays.Add(row);
        if (message.AlbumId is null)
        {
            await StartAsync(row, now, ct);
        }

        await SaveAsync(ct);
    }

    /// <summary>
    /// An edit of a linked channel's post (E19-11, ADR-0254): a post still on its way takes the newer message; a post the
    /// bridge made is made again from it. An edit of a post the bridge did not carry, or of an unlinked channel, changes
    /// nothing.
    /// </summary>
    private async Task ReviseAsync(TelegramMessageReceived message, CancellationToken ct)
    {
        var channel = message.Chat.Id.ToString(CultureInfo.InvariantCulture);
        if (await channels.RelayOfAsync(channel, ct) is null)
        {
            return;
        }

        var now = time.GetUtcNow();
        var album = message.AlbumId;
        var waiting = await db.TelegramRelays.FirstOrDefaultAsync(
            r => r.Channel == channel && (r.Status == TelegramRelayStatus.Collecting || r.Status == TelegramRelayStatus.Copying)
                && (r.Message == message.MessageId || (album != null && r.AlbumId == album)),
            ct);
        if (waiting is not null)
        {
            if (waiting.Revise(message, now))
            {
                await db.SaveChangesAsync(ct);
            }

            return;
        }

        if (await edits.ReviseAsync(message, ct))
        {
            await SaveAsync(ct);
        }
    }

    /// <summary>
    /// The time of a relay has come: an album's window is over, so its post goes on; a post that waited too long for its
    /// files asks for them again. A relay that moved on is left as it is.
    /// </summary>
    public async Task DueAsync(Guid relayId, CancellationToken ct)
    {
        var row = await db.TelegramRelays.SingleOrDefaultAsync(r => r.Id == relayId, ct);
        var now = time.GetUtcNow();
        if (row?.DueAt is not { } due || due > now)
        {
            return;
        }

        if (row.Status == TelegramRelayStatus.Collecting)
        {
            await StartAsync(row, now, ct);
        }
        else if (row.Status == TelegramRelayStatus.Copying && !await CarryAsync(row, now, ct))
        {
            await AskForFilesAsync(row, row.Messages, now, ct);
        }

        await SaveAsync(ct);
    }

    /// <summary>A file of the owner is copied or refused: the posts of the owner that waited for it may go on.</summary>
    public async Task CopiedAsync(Guid ownerAccountId, CancellationToken ct)
    {
        var waiting = await db.TelegramRelays
            .Where(r => r.AccountId == ownerAccountId && r.Status == TelegramRelayStatus.Copying)
            .OrderBy(r => r.Message)
            .ToListAsync(ct);
        var now = time.GetUtcNow();
        var moved = false;
        foreach (var row in waiting)
        {
            moved |= await CarryAsync(row, now, ct);
        }

        moved |= await edits.CopiedAsync(ownerAccountId, ct);

        if (moved)
        {
            await SaveAsync(ct);
        }
    }

    /// <summary>The relays whose time has come, for the pass of the workers to nudge.</summary>
    public async Task<IReadOnlyList<Guid>> DueRelaysAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        return await db.TelegramRelays.AsNoTracking()
            .Where(r => (r.Status == TelegramRelayStatus.Collecting || r.Status == TelegramRelayStatus.Copying) && r.DueAt <= now)
            .OrderBy(r => r.DueAt)
            .Select(r => r.Id)
            .Take(100)
            .ToListAsync(ct);
    }

    private async Task SaveAsync(CancellationToken ct)
    {
        await db.SaveChangesAsync(ct);
        await feed.InvalidateAsync(ct);
    }

    // The whole post is there: it is left out by its kind, asks for its files, or is made at once.
    private async Task StartAsync(TelegramRelay row, DateTimeOffset now, CancellationToken ct)
    {
        var parts = row.Messages;
        if (await LeftOutAsync(row, parts, ct) is { } reason)
        {
            row.Skipped(reason, now);
            return;
        }

        // The filter as the author has it now (FR-TG-7, ADR-0249): a change applies to the next post at once. A post left
        // out by it asks for no files.
        if (await channels.RelayOfAsync(row.Channel, ct) is { } current && !TelegramRelayRules.Passes(parts, current.Filters))
        {
            row.Skipped(TelegramRelayReason.Filtered, now);
            return;
        }

        if (TelegramImportRules.Files(parts).Count > 0)
        {
            await AskForFilesAsync(row, parts, now, ct);
            return;
        }

        await MakeAsync(row, parts, new Dictionary<string, TelegramStoredMedia>(StringComparer.Ordinal), now, ct);
    }

    private async Task AskForFilesAsync(
        TelegramRelay row, IReadOnlyList<TelegramMessageReceived> parts, DateTimeOffset now, CancellationToken ct)
    {
        row.WaitForFiles(now);
        await publish.Publish(new CopyTelegramMedia(row.AccountId, TelegramImportRules.Files(parts)), ct);
    }

    // Makes the post once every file it waits for is finished; false while some are not.
    private async Task<bool> CarryAsync(TelegramRelay row, DateTimeOffset now, CancellationToken ct)
    {
        var parts = row.Messages;
        if (await LeftOutAsync(row, parts, ct) is { } reason)
        {
            row.Skipped(reason, now);
            return true;
        }

        var wanted = TelegramPostConverter.MediaToStore(parts).Select(m => m.FileUniqueId).Distinct(StringComparer.Ordinal).ToList();
        var found = await copies.FindAsync(row.AccountId, wanted, ct);
        if (found.Count < wanted.Count || found.Any(c => !c.Finished))
        {
            return false;
        }

        var stored = found.Where(c => c.MediaFileId is not null).ToDictionary(
            c => c.FileUniqueId, c => new TelegramStoredMedia(c.MediaFileId!.Value, c.Size ?? 0), StringComparer.Ordinal);
        await MakeAsync(row, parts, stored, now, ct);
        return true;
    }

    // A repost, the code of the link, an empty message and a post already on the platform are not carried (ADR-0241).
    private async Task<TelegramRelayReason?> LeftOutAsync(
        TelegramRelay row, IReadOnlyList<TelegramMessageReceived> parts, CancellationToken ct)
    {
        if (TelegramRelayRules.Skipped(parts, row.Channel) is { } reason)
        {
            return reason;
        }

        var key = Key(parts);
        return await db.Posts.IgnoreQueryFilters().AnyAsync(p => p.SourceChannel == row.Channel && p.SourceMessage == key, ct)
            ? TelegramRelayReason.AlreadyThere
            : null;
    }

    private async Task MakeAsync(
        TelegramRelay row,
        IReadOnlyList<TelegramMessageReceived> parts,
        IReadOnlyDictionary<string, TelegramStoredMedia> stored,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var first = parts[0];
        var url = TelegramLinks.Message(first.Chat, first.MessageId);
        var content = TelegramPostConverter.Convert(parts, stored);
        var result = validator.Validate(JsonSerializer.SerializeToElement(content.Document));
        var body = result.IsValid ? result.Document!.ToJsonString() : null;
        if (body is null || PostChecks.Problems(content.Title, body, validator).Count > 0)
        {
            row.Failed(now);
            return;
        }

        // The polls are saved under the post first (ADR-0146).
        var id = Guid.CreateVersion7(now);
        var document = JsonNode.Parse(body)!.AsObject();
        if ((await PostPollBlocks.SaveAsync(document, id, row.AccountId, polls, ct)).Count > 0)
        {
            row.Failed(now);
            return;
        }

        var post = Post.CreateImported(
            id, row.AccountId, row.BlogId, content.Title, document.ToJsonString(),
            new PostSource(row.Channel, Key(parts), url, first.SentAt), now);
        db.Posts.Add(post);
        // Its edits in the channel follow it (E19-11, ADR-0254).
        db.TelegramPostSyncs.Add(TelegramPostSync.Track(post, row.Channel, parts, now));
        if (row.Mode == ChannelRelayMode.Auto)
        {
            // A live publication, not an archive (unlike the import, ADR-0241): the author's restrictions, the antispam
            // and the premoderation of new accounts apply as to the author's own «Опубликовать» (ADR-0171, ADR-0172,
            // ADR-0188). A post that may not be published waits as a proposal instead of being lost.
            if (await restrictions.ContentBlockedAsync(row.AccountId, ct) is not null)
            {
                await ProposeAsync(row, post, url, TelegramRelayReason.Restricted, now, ct);
                return;
            }

            var verdict = await PostPublication.PublishAsync(post, db, publish, spam, now, ct);
            if (verdict.IsRejected)
            {
                await ProposeAsync(row, post, url, TelegramRelayReason.Rejected, now, ct);
                return;
            }

            row.Published(post.Id, now);
            return;
        }

        await ProposeAsync(row, post, url, null, now, ct);
    }

    private async Task ProposeAsync(
        TelegramRelay row, Post post, Uri url, TelegramRelayReason? reason, DateTimeOffset now, CancellationToken ct)
    {
        row.Proposed(post.Id, reason, now);
        await publish.Publish(new TelegramPostProposed(post.Id, row.BlogId, row.AccountId, row.Channel, url, now), ct);
    }

    private static string Key(IReadOnlyList<TelegramMessageReceived> post) =>
        post[0].MessageId.ToString(CultureInfo.InvariantCulture);
}
