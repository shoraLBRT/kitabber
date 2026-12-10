using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Platform.Messaging;
using Platform.Modules.Editor.Contracts;
using Platform.Modules.Media.Contracts;
using Platform.Modules.Moderation.Contracts;
using Platform.Modules.Polls.Contracts;
using Platform.Modules.Posts.Contracts;
using Platform.Telegram.Contracts;
using Platform.Telegram.Conversion;

namespace Platform.Modules.Posts.Telegram;

/// <summary>
/// What the bridge knows of a post it carried over from a channel (E19-11, FR-TG-4, ADR-0254): the channel's messages of
/// the post as last seen, the fingerprint of the title and the body the bridge last wrote into the post, and the edit of
/// the channel offered to the author instead of overwriting their own. One row per post made by the relay or the import.
/// </summary>
public sealed class TelegramPostSync
{
    private TelegramPostSync()
    {
    }

    public Guid PostId { get; private set; }

    /// <summary>The channel as the link names it: the chat id in Telegram as a string.</summary>
    public string Channel { get; private set; } = string.Empty;

    /// <summary>The number of the post's first message: its source key.</summary>
    public int Message { get; private set; }

    /// <summary>The album of the post's messages; <c>null</c> for a single message.</summary>
    public string? AlbumId { get; private set; }

    /// <summary>The author of the post.</summary>
    public Guid AccountId { get; private set; }

    /// <summary>The messages of the post as JSON, each in the newest version seen.</summary>
    public string Parts { get; private set; } = "[]";

    /// <summary>
    /// The fingerprint of the title and the body the bridge last wrote (<see cref="Fingerprint"/>): a post that no longer
    /// has it was edited on the platform, and an edit of the channel is offered instead of applied.
    /// </summary>
    public string SyncedHash { get; private set; } = string.Empty;

    /// <summary>The title of the offered edit.</summary>
    public string? OfferedTitle { get; private set; }

    /// <summary>The cleaned block document of the offered edit; <c>null</c> when none is offered.</summary>
    public string? OfferedBody { get; private set; }

    public DateTimeOffset? OfferedAt { get; private set; }

    /// <summary>When the edit started waiting for the copies of its files; <c>null</c> when it waits for nothing.</summary>
    public DateTimeOffset? WaitingSince { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>Two edits of one album race: the later save is tried again.</summary>
    public int Revision { get; private set; }

    public bool HasOffer => OfferedBody is not null;

    public IReadOnlyList<TelegramMessageReceived> Messages =>
        [.. TelegramImportRules.Deserialize(Parts).OrderBy(m => m.MessageId)];

    /// <summary>The post just made of <paramref name="parts"/> by the relay or the import.</summary>
    public static TelegramPostSync Track(
        Post post, string channel, IReadOnlyList<TelegramMessageReceived> parts, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(post);
        ArgumentNullException.ThrowIfNull(parts);
        return new TelegramPostSync
        {
            PostId = post.Id,
            Channel = channel,
            Message = parts.Min(m => m.MessageId),
            AlbumId = parts.Select(m => m.AlbumId).FirstOrDefault(a => a is not null),
            AccountId = post.AuthorAccountId,
            Parts = TelegramImportRules.Serialize(parts.OrderBy(m => m.MessageId)),
            SyncedHash = Fingerprint(post.Title, post.Body),
            UpdatedAt = now,
        };
    }

    /// <summary>
    /// Takes in a newer version of one of the post's messages; <c>false</c> when the version is not newer than the one
    /// seen, which happens when an event comes again or late.
    /// </summary>
    public bool Revise(TelegramMessageReceived message, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(message);
        var messages = Messages;
        if (messages.FirstOrDefault(m => m.MessageId == message.MessageId) is { } seen
            && !message.Supersedes(seen.RevisedAt, seen.UpdateId))
        {
            return false;
        }

        Parts = TelegramImportRules.Serialize(
            messages.Where(m => m.MessageId != message.MessageId).Append(message).OrderBy(m => m.MessageId));
        Touch(now);
        return true;
    }

    /// <summary>The edit asked for the copies of its files; it is made again when they are there.</summary>
    public void WaitForFiles(DateTimeOffset now)
    {
        WaitingSince ??= now;
        Touch(now);
    }

    /// <summary>The post now holds what the bridge wrote: any offer is over.</summary>
    public void Synced(Post post, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(post);
        SyncedHash = Fingerprint(post.Title, post.Body);
        EndOffer(now);
    }

    /// <summary>The edit of the channel waits for the author, replacing any earlier offer.</summary>
    public void Offer(string? title, string body, DateTimeOffset now)
    {
        OfferedTitle = title;
        OfferedBody = body;
        OfferedAt = now;
        WaitingSince = null;
        Touch(now);
    }

    /// <summary>Nothing is offered or waited for any more.</summary>
    public void EndOffer(DateTimeOffset now)
    {
        OfferedTitle = null;
        OfferedBody = null;
        OfferedAt = null;
        WaitingSince = null;
        Touch(now);
    }

    /// <summary>
    /// The fingerprint of a post's title and body: SHA-256 of both, as lowercase hex. The body is compared as JSON, not as
    /// text: the database stores it as <c>jsonb</c>, which spaces and orders it its own way.
    /// </summary>
    public static string Fingerprint(string? title, string body) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{title}\u0000{Canonical(body)}")));

    /// <summary>The JSON of <paramref name="json"/> with the properties of every object in ordinal order, without spaces.</summary>
    public static string Canonical(string json) => Sorted(JsonNode.Parse(json))?.ToJsonString() ?? "null";

    private static JsonNode? Sorted(JsonNode? node) => node switch
    {
        JsonObject o => new JsonObject(o.OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => KeyValuePair.Create(p.Key, Sorted(p.Value)))),
        JsonArray a => new JsonArray([.. a.Select(Sorted)]),
        null => null,
        _ => node.DeepClone(),
    };

    private void Touch(DateTimeOffset now)
    {
        UpdatedAt = now;
        Revision++;
    }
}

/// <summary>
/// Edits of a channel's posts on the platform (E19-11, FR-TG-4, ADR-0254). An edit in Telegram makes the post again from
/// the newest versions of its messages: a post the author has not edited on the platform takes it as a new version, through
/// the checks of any edit; a post the author edited keeps their text, and the channel's edit is offered to them.
/// </summary>
public sealed class TelegramEdits(
    PostsDbContext db,
    ITelegramMediaCopies copies,
    IBlockDocumentValidator validator,
    IPostPolls polls,
    TelegramEditOffers offers,
    IModuleOutbox<PostsDbContext> publish,
    TimeProvider time)
{
    /// <summary>
    /// An edited message of a channel: the post it belongs to is made again. <c>false</c> when the bridge made no post of
    /// it. The caller saves the change.
    /// </summary>
    public async Task<bool> ReviseAsync(TelegramMessageReceived message, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(message);
        var channel = message.Chat.Id.ToString(CultureInfo.InvariantCulture);
        var album = message.AlbumId;
        var sync = await db.TelegramPostSyncs.FirstOrDefaultAsync(
            s => s.Channel == channel && (s.Message == message.MessageId || (album != null && s.AlbumId == album)), ct);
        if (sync is null)
        {
            return false;
        }

        var now = time.GetUtcNow();
        if (sync.Revise(message, now))
        {
            await RebuildAsync(sync, now, ct);
        }

        return true;
    }

    /// <summary>A file of the owner is copied or refused: the edits that waited for files are made again. The caller saves.</summary>
    public async Task<bool> CopiedAsync(Guid ownerAccountId, CancellationToken ct)
    {
        var waiting = await db.TelegramPostSyncs
            .Where(s => s.AccountId == ownerAccountId && s.WaitingSince != null)
            .ToListAsync(ct);
        var now = time.GetUtcNow();
        foreach (var sync in waiting)
        {
            await RebuildAsync(sync, now, ct);
        }

        return waiting.Count > 0;
    }

    // Makes the post again from the newest messages: applies it, offers it, or waits for its files.
    private async Task RebuildAsync(TelegramPostSync sync, DateTimeOffset now, CancellationToken ct)
    {
        var post = await db.Posts.SingleOrDefaultAsync(p => p.Id == sync.PostId, ct);
        if (post is null || post.IsRepost)
        {
            // A deleted post is not brought back by an edit (ADR-0243).
            sync.EndOffer(now);
            return;
        }

        var parts = sync.Messages;
        var wanted = TelegramPostConverter.MediaToStore(parts).Select(m => m.FileUniqueId).Distinct(StringComparer.Ordinal).ToList();
        var found = await copies.FindAsync(sync.AccountId, wanted, ct);
        if (found.Count < wanted.Count || found.Any(c => !c.Finished))
        {
            if (sync.WaitingSince is null)
            {
                await publish.Publish(new CopyTelegramMedia(sync.AccountId, TelegramImportRules.Files(parts)), ct);
            }

            sync.WaitForFiles(now);
            return;
        }

        var stored = found.Where(c => c.MediaFileId is not null).ToDictionary(
            c => c.FileUniqueId, c => new TelegramStoredMedia(c.MediaFileId!.Value, c.Size ?? 0), StringComparer.Ordinal);
        var content = TelegramPostConverter.Convert(parts, stored);
        var result = validator.Validate(JsonSerializer.SerializeToElement(content.Document));
        var body = result.IsValid ? result.Document!.ToJsonString() : null;
        if (body is null || PostChecks.Problems(content.Title, body, validator).Count > 0)
        {
            // An edit that does not make a valid post is left out: the post stays as it was.
            sync.EndOffer(now);
            return;
        }

        var document = JsonNode.Parse(body)!.AsObject();
        if ((await PostPollBlocks.SaveAsync(document, post.Id, sync.AccountId, polls, ct)).Count > 0)
        {
            sync.EndOffer(now);
            return;
        }

        body = document.ToJsonString();
        if (TelegramPostSync.Fingerprint(post.Title, post.Body) == sync.SyncedHash)
        {
            if (sync.HasOffer)
            {
                await offers.EndOfferAsync(sync, now, ct);
            }

            await offers.ApplyAsync(sync, post, content.Title, body, now, ct);
            return;
        }

        // The author edited the post on the platform: their text stays, the channel's edit is offered (FR-TG-4).
        if (sync.OfferedBody is { } offered && sync.OfferedTitle == content.Title
            && TelegramPostSync.Canonical(offered) == TelegramPostSync.Canonical(body))
        {
            return;
        }

        await offers.EndOfferAsync(sync, now, ct);
        sync.Offer(content.Title, body, now);
        await publish.Publish(new TelegramPostEditOffered(post.Id, post.BlogId, sync.AccountId, now), ct);
    }
}

/// <summary>
/// Writing the channel's edit into a post and ending an offer (E19-11, ADR-0254): shared by the workers, which apply an
/// edit of a post the author has not touched, and the API, where the author applies or dismisses an offered one.
/// </summary>
public sealed class TelegramEditOffers(PostsDbContext db, ISpamCheck spam, IModuleOutbox<PostsDbContext> publish)
{
    /// <summary>
    /// Writes <paramref name="title"/> and <paramref name="body"/> into the post as an edit of its author: a version of a
    /// published post, the antispam, search and new mentions, as the editor's save does (ADR-0156, ADR-0172). A rejected
    /// edit leaves the post as it was. The caller saves the change.
    /// </summary>
    public async Task<SpamVerdict> ApplyAsync(
        TelegramPostSync sync, Post post, string? title, string body, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(sync);
        ArgumentNullException.ThrowIfNull(post);
        if (post.Title == PostRules.CleanTitle(title)
            && TelegramPostSync.Canonical(post.Body) == TelegramPostSync.Canonical(body))
        {
            sync.Synced(post, now);
            return SpamVerdict.Clean;
        }

        var published = post.Status == PostStatus.Published;
        var mentionedBefore = published ? PostMentions.Notified(post.Body) : [];
        var baseline = await PostVersions.BaselineAsync(db, post, ct);
        post.Edit(post.BlogId, title, body, now);
        if (!published)
        {
            // A proposal not answered yet is a draft: it changes without a version (ADR-0156).
            sync.Synced(post, now);
            return SpamVerdict.Clean;
        }

        var verdict = await spam.CheckAsync(PostSpam.Request(post), ct);
        if (verdict.IsRejected)
        {
            await db.Entry(post).ReloadAsync(ct);
            return verdict;
        }

        await PostVersions.RecordAsync(db, post, PostVersionKind.Edited, post.UpdatedAt, baseline, ct: ct);
        await publish.Publish(new PostChanged(post.Id, post.UpdatedAt), ct);
        if (!verdict.IsHeld && PostMentions.Notified(post.Body).Except(mentionedBefore).ToList() is { Count: > 0 } added)
        {
            await publish.Publish(new PostMentioned(post.Id, post.AuthorAccountId, added, post.UpdatedAt), ct);
        }

        sync.Synced(post, now);
        return verdict;
    }

    /// <summary>Ends the offer of <paramref name="sync"/>, if any, and takes its notification away.</summary>
    public async Task EndOfferAsync(TelegramPostSync sync, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(sync);
        if (sync.OfferedAt is { } offeredAt)
        {
            await publish.Publish(new TelegramPostEditSettled(sync.PostId, sync.AccountId, offeredAt), ct);
        }

        sync.EndOffer(now);
    }
}
