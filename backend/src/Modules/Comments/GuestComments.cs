using System.Globalization;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Platform.Messaging;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Moderation.Contracts;
using Platform.Modules.Posts.Contracts;
using Platform.Telegram.Contracts;
using Platform.Telegram.Conversion;

namespace Platform.Modules.Comments;

/// <summary>
/// The guest comments from the discussion group of a linked channel (E19-13, FR-TG-6, ADR-0245), in the workers. The
/// copy of a channel's post in its group opens a thread (<see cref="GuestThread"/>); a message of the thread becomes a
/// guest comment under the platform post of the channel's post, under the comment it replies to; an edit changes the
/// text. Each comment passes the antispam and the vocabulary filter as a guest one. Nothing is taken from a channel whose
/// author has not turned the guest comments on. The changes are saved by the consumer's inbox after it returns.
/// </summary>
public sealed class GuestComments(
    CommentsDbContext db,
    IBlogChannels channels,
    IPostDirectory posts,
    ISpamCheck spam,
    CommentLimits limits,
    TimeProvider time)
{
    /// <summary>
    /// A message of the gateway: a group's copy of a channel post, a comment, an edit of one; anything else is left. The
    /// bus does not keep the order of the gateway (ADR-0236): a comment whose thread or parent is not there yet throws
    /// <see cref="GuestCommentNotReadyException"/> while <paramref name="mayWait"/>, so that the bus tries it again a
    /// little later; on the last try it goes without them — under the post, or not at all without its thread. A message
    /// read from the history (<paramref name="fromHistory"/>, ADR-0255) is not counted as a repeat by the antispam: an
    /// archive is not a flood.
    /// </summary>
    public async Task ReceiveAsync(TelegramMessageReceived message, bool mayWait, bool fromHistory, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (message.Chat.Kind != TelegramChatKind.Group)
        {
            return;
        }

        if (GuestCommentRules.CopiedPost(message) is { } copied)
        {
            await OpenThreadAsync(message, copied.Channel, copied.Message, ct);
        }
        else if (message.ThreadId is { } copy && message.Sender is not null)
        {
            await CommentAsync(message, copy, mayWait, fromHistory, ct);
        }
    }

    private async Task OpenThreadAsync(TelegramMessageReceived message, string channel, string channelMessage, CancellationToken ct)
    {
        var group = GuestCommentRules.Key(message.Chat.Id);
        var copy = GuestCommentRules.Key(message.MessageId);
        // The thread of any linked channel is kept — it holds numbers only, no one's text — so that its comments do not
        // wait for it in vain while the author keeps them off.
        if (await channels.BlogOfAsync(channel, ct) is null
            || await db.GuestThreads.AnyAsync(t => t.Group == group && t.CopyMessage == copy, ct))
        {
            return;
        }

        var post = await posts.FindTelegramPostAsync(channel, channelMessage, ct);
        db.GuestThreads.Add(GuestThread.Of(group, copy, channel, channelMessage, post, message.SentAt));
    }

    private async Task CommentAsync(
        TelegramMessageReceived message, int copy, bool mayWait, bool fromHistory, CancellationToken ct)
    {
        var group = GuestCommentRules.Key(message.Chat.Id);
        var copyKey = GuestCommentRules.Key(copy);
        var thread = await db.GuestThreads.SingleOrDefaultAsync(t => t.Group == group && t.CopyMessage == copyKey, ct);
        if (thread is null && mayWait)
        {
            throw new GuestCommentNotReadyException("The thread of the comment is not known yet.");
        }

        // A message outside a known thread, or of a channel whose author keeps the comments off, is not carried.
        if (thread is null || !await channels.TakesGuestCommentsAsync(thread.Channel, ct))
        {
            return;
        }

        if (thread.PostId is null
            && await posts.FindTelegramPostAsync(thread.Channel, thread.ChannelMessage, ct) is { } found)
        {
            thread.LeadTo(found);
        }

        if (thread.PostId is not { } postId)
        {
            return;
        }

        var key = GuestCommentRules.Key(message.MessageId);
        var known = await db.Comments.IgnoreQueryFilters()
            .SingleOrDefaultAsync(c => c.SourceChannel == group && c.SourceMessage == key, ct);
        if (known is not null)
        {
            await EditAsync(known, message, fromHistory, ct);
            return;
        }

        if (GuestCommentRules.Text(message) is not { } text)
        {
            return;
        }

        var parent = await ParentAsync(message, group, copy, postId, mayWait, ct);
        // A reply under a comment the post's author deleted with its thread (#232) goes with it.
        if (parent is { IsDeleted: true, ModeratedAt: null })
        {
            return;
        }

        var comment = Comment.CreateGuest(
            postId,
            parent,
            GuestCommentRules.Author(message),
            new CommentSource(group, key, TelegramLinks.Message(message.Chat, message.MessageId), message.SentAt),
            text,
            message.SentAt);
        var verdict = await spam.CheckAsync(
            new SpamCheckRequest(
                SpamContentKinds.Comment, comment.Id, postId, SpamCheckRequest.GuestAuthor, comment.Text,
                GuestCommentRules.Links(message), ChecksRepeats: !fromHistory),
            ct);
        if (verdict.IsRejected)
        {
            return;
        }

        if (verdict.IsHeld)
        {
            comment.Hold(comment.CreatedAt);
        }

        db.Comments.Add(comment);
    }

    // The comment replied to, in the same post's thread; a reply deeper than the tree allows goes under the deepest
    // ancestor it may (ADR-0245). A reply to a message that was not carried — one without text, one the antispam
    // rejected — is a comment under the post once the bus stops trying.
    private async Task<Comment?> ParentAsync(
        TelegramMessageReceived message, string group, int copy, Guid postId, bool mayWait, CancellationToken ct)
    {
        if (message.ReplyToMessageId is not { } replied || replied == copy)
        {
            return null;
        }

        var key = GuestCommentRules.Key(replied);
        var parent = await db.Comments.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(c => c.SourceChannel == group && c.SourceMessage == key && c.PostId == postId, ct);
        if (parent is null && mayWait)
        {
            throw new GuestCommentNotReadyException("The comment replied to is not known yet.");
        }

        while (parent is not null && parent.Depth >= limits.MaxDepth && parent.ParentId is { } up)
        {
            parent = await db.Comments.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(c => c.Id == up, ct);
        }

        return parent;
    }

    // An edit made in Telegram changes the text, when it is newer than the one kept and passes the checks; a comment
    // deleted on the platform stays deleted. A repeated or older version changes nothing.
    private async Task EditAsync(Comment comment, TelegramMessageReceived message, bool fromHistory, CancellationToken ct)
    {
        if (comment.IsDeleted
            || message.EditedAt is null
            || message.RevisedAt <= (comment.EditedAt ?? comment.CreatedAt)
            || GuestCommentRules.Text(message) is not { } text)
        {
            return;
        }

        var under = comment.Path + CommentPath.Separator;
        var replied = await db.Comments.IgnoreQueryFilters()
            .AnyAsync(c => c.PostId == comment.PostId && c.Path.StartsWith(under), ct);
        var verdict = await spam.CheckAsync(
            new SpamCheckRequest(
                SpamContentKinds.Comment, comment.Id, comment.PostId, SpamCheckRequest.GuestAuthor,
                CommentRules.CleanText(text) ?? text, GuestCommentRules.Links(message), MayHold: !replied,
                ChecksRepeats: !fromHistory),
            ct);
        // As on the platform (ADR-0172): a rejected edit is not made; one to review is not made either when the comment
        // has replies, since a hidden node in the middle of a branch breaks the tree.
        if (verdict.IsRejected || (verdict.IsHeld && replied))
        {
            return;
        }

        comment.Edit(text, message.RevisedAt);
        if (verdict.IsHeld)
        {
            comment.Hold(time.GetUtcNow());
        }
    }
}

/// <summary>How a message of a discussion group becomes a guest comment (FR-TG-6, ADR-0245).</summary>
public static class GuestCommentRules
{
    /// <summary>A Telegram id or number as the keys of the platform keep it.</summary>
    public static string Key(long value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// The channel and its post a message of a group is the automatic copy of, which opens the post's thread; <c>null</c>
    /// for any other message. Only Telegram makes such a copy, and only from the channel the group is linked to.
    /// </summary>
    public static (string Channel, string Message)? CopiedPost(TelegramMessageReceived message)
    {
        ArgumentNullException.ThrowIfNull(message);
        return message.Chat.Kind == TelegramChatKind.Group
            && message.Forward is { Automatic: true, ChatId: { } channel, MessageId: { } post }
                ? (Key(channel), Key(post))
                : null;
    }

    /// <summary>
    /// The text of the comment: the message's text or caption, trimmed and cut to <see cref="CommentRules.MaxTextLength"/>;
    /// <c>null</c> for a message without text — a sticker, a photo without a caption — which is not carried.
    /// </summary>
    public static string? Text(TelegramMessageReceived message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var text = message.Text.Trim();
        return text.Length == 0 ? null
            : text.Length <= CommentRules.MaxTextLength ? text
            : text[..CommentRules.MaxTextLength].TrimEnd();
    }

    /// <summary>
    /// The author as the reader sees them: the public name only, cut to <see cref="CommentRules.MaxGuestNameLength"/>; it
    /// leads to their profile in Telegram when they have a public name there, otherwise to the message itself. No photo
    /// and nothing else of theirs is kept.
    /// </summary>
    public static GuestAuthor Author(TelegramMessageReceived message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var sender = message.Sender ?? throw new ArgumentException("A comment has its author.", nameof(message));
        var name = sender.Name.Trim();
        if (name.Length == 0)
        {
            name = "Гость из Telegram";
        }

        if (name.Length > CommentRules.MaxGuestNameLength)
        {
            name = name[..CommentRules.MaxGuestNameLength].TrimEnd();
        }

        var url = string.IsNullOrWhiteSpace(sender.Username)
            ? TelegramLinks.Message(message.Chat, message.MessageId)
            : new Uri($"https://t.me/{Uri.EscapeDataString(sender.Username.Trim().TrimStart('@'))}");
        return new GuestAuthor(name, url);
    }

    /// <summary>The links of the message for the antispam: the addresses written in the text and those behind its words.</summary>
    public static IReadOnlyList<string> Links(TelegramMessageReceived message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var links = new List<string>();
        foreach (var entity in message.Entities)
        {
            if (entity.Type == "text_link" && !string.IsNullOrWhiteSpace(entity.Url))
            {
                links.Add(entity.Url);
            }
            else if (entity.Type == "url" && entity.Offset >= 0 && entity.Length > 0
                && entity.Offset + entity.Length <= message.Text.Length)
            {
                links.Add(message.Text.Substring(entity.Offset, entity.Length));
            }
        }

        return links;
    }
}

/// <summary>A comment came before its thread or its parent: the bus tries it again a little later.</summary>
public sealed class GuestCommentNotReadyException(string message) : Exception(message);

/// <summary>
/// Carries the messages of discussion groups over as guest comments (E19-13, ADR-0245). A comment may wait for its
/// thread or parent while the bus retries it (<c>ConfigureRetries</c> of the messaging: three more tries within about
/// two seconds); the last try takes it as it is.
/// </summary>
public sealed class GuestCommentConsumer(GuestComments comments) : IConsumer<TelegramMessageReceived>
{
    /// <summary>The tries of the bus after the first one.</summary>
    public const int Retries = 3;

    public async Task Consume(ConsumeContext<TelegramMessageReceived> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        await comments.ReceiveAsync(
            context.Message, mayWait: context.GetRetryAttempt() < Retries, fromHistory: false, context.CancellationToken);
    }
}

/// <summary>The inbox of the Comments schema for <see cref="GuestCommentConsumer"/> (ADR-0005).</summary>
public sealed class GuestCommentConsumerDefinition : ModuleConsumerDefinition<GuestCommentConsumer, CommentsDbContext>;

/// <summary>
/// The comments under the past posts of a channel, read from its discussion group when the history is imported (E19-15,
/// ADR-0255). A page goes through <see cref="GuestComments"/> as the live messages do — the copy opens the thread, every
/// comment passes the same checks, keeps its date and its place in the tree, a comment already carried is not doubled,
/// one deleted on the platform does not come back — oldest first and saved one by one, so that a reply finds the comment
/// it answers; then the next page is asked for under the same request. Nothing is taken from a channel whose author keeps
/// the guest comments off.
/// </summary>
public sealed class GuestCommentHistory(GuestComments comments, CommentsDbContext db, ITelegramGateway gateway)
{
    /// <summary>The comments asked for in one page: the most the gateway gives at once.</summary>
    public const int PageSize = 100;

    public async Task ReadAsync(TelegramCommentsRead page, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (page.Copy is not { } copy)
        {
            return;
        }

        await comments.ReceiveAsync(copy, mayWait: false, fromHistory: true, ct);
        await db.SaveChangesAsync(ct);
        foreach (var message in page.Messages
            .Where(m => m.Chat.Id == copy.Chat.Id && m.ThreadId == copy.MessageId)
            .OrderBy(m => m.MessageId))
        {
            await comments.ReceiveAsync(message, mayWait: false, fromHistory: true, ct);
            await db.SaveChangesAsync(ct);
        }

        if (page.NextAfterMessageId is { } next)
        {
            await gateway.ReadCommentsAsync(
                new ReadTelegramComments(page.RequestId, page.ChannelId, page.MessageId, next, PageSize), ct);
        }
    }
}

/// <summary>Carries the pages of comments the gateway read for an import (ADR-0255).</summary>
public sealed class GuestCommentHistoryConsumer(GuestCommentHistory history) : IConsumer<TelegramCommentsRead>
{
    public Task Consume(ConsumeContext<TelegramCommentsRead> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return history.ReadAsync(context.Message, context.CancellationToken);
    }
}

/// <summary>The inbox of the Comments schema for <see cref="GuestCommentHistoryConsumer"/> (ADR-0005).</summary>
public sealed class GuestCommentHistoryConsumerDefinition
    : ModuleConsumerDefinition<GuestCommentHistoryConsumer, CommentsDbContext>;
