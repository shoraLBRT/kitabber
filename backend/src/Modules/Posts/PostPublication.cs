using Microsoft.EntityFrameworkCore;
using Platform.Messaging;
using Platform.Modules.Moderation.Contracts;
using Platform.Modules.Posts.Contracts;
using Platform.Modules.Posts.Telegram;

namespace Platform.Modules.Posts;

/// <summary>
/// The publication of a post that passed <see cref="PostChecks"/>: the antispam, the post, its version and its events in
/// one change. The author's «Опубликовать» (ADR-0046, ADR-0172, ADR-0188) and a new post of a channel relayed by itself
/// (ADR-0242) go the same way. The caller saves the change.
/// </summary>
internal static class PostPublication
{
    /// <summary>
    /// Publishes <paramref name="post"/> unless the antispam rejects it: a rejected post stays a draft. The verdict says
    /// whether it was rejected or held for a moderator.
    /// </summary>
    public static async Task<SpamVerdict> PublishAsync(
        Post post,
        PostsDbContext db,
        IModuleOutbox<PostsDbContext> outbox,
        ISpamCheck spam,
        DateTimeOffset now,
        CancellationToken ct)
    {
        // The antispam goes last (ADR-0172): a rejected draft stays a draft; one held for a moderator is published, out
        // of the feeds until approved, and its first publication tells no one. The first publication of a post of a new
        // account is premoderated (ADR-0188): the antispam counts the author's posts.
        var request = PostSpam.Request(post);
        if (post.PublishedAt is null)
        {
            request = request with
            {
                AuthorPostsBefore = await db.Posts.CountAsync(
                    p => p.AuthorAccountId == post.AuthorAccountId && p.Id != post.Id
                        && p.Status == PostStatus.Published && p.RepostOfPostId == null,
                    ct),
            };
        }

        var verdict = await spam.CheckAsync(request, ct);
        if (verdict.IsRejected)
        {
            return verdict;
        }

        // A post taken off and published again (ADR-0155) was announced the first time: no one is notified twice.
        var first = post.PublishedAt is null;
        var announced = first && !verdict.IsHeld;
        post.Publish(now);
        // What readers are shown from now on is a version (ADR-0156); publishing again after taking off is one too.
        await PostVersions.RecordAsync(
            db, post, first ? PostVersionKind.Published : PostVersionKind.Republished, post.UpdatedAt, ct: ct);
        // The post and its events are one change (ADR-0094): search finds it from then on, and the subscribers who
        // asked for it are notified (ADR-0118).
        await outbox.Publish(new PostChanged(post.Id, post.UpdatedAt), ct);
        if (announced)
        {
            await outbox.Publish(new PostPublished(post.Id, post.BlogId, post.AuthorAccountId, post.PublishedAt!.Value), ct);
        }

        // A proposal of a channel's post is answered by its publication, wherever it came from (ADR-0243).
        await TelegramProposals.SettleAsync(post, published: true, db, outbox, now, ct);

        if (announced && await PostReplies.RepliedAsync(post, db, ct) is { } replied)
        {
            // The original's author is told of a reply once, at its first publication (ADR-0163).
            await outbox.Publish(replied, ct);
        }

        if (announced && PostMentions.Notified(post.Body) is { Count: > 0 } mentioned)
        {
            // The blogs the post mentions are told (ADR-0148).
            await outbox.Publish(new PostMentioned(post.Id, post.AuthorAccountId, mentioned, post.PublishedAt!.Value), ct);
        }

        return verdict;
    }
}
