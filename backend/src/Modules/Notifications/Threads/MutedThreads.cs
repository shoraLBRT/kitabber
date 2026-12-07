using Microsoft.EntityFrameworkCore;

namespace Platform.Modules.Notifications.Threads;

/// <summary>
/// A thread an account unsubscribed from (E12-08, FR-NOTIFY, ADR-0214): all the comments under one post. The row stays until
/// the person brings the notifications back or deletes the account.
/// </summary>
public sealed class MutedThread
{
    public Guid AccountId { get; init; }

    public Guid PostId { get; init; }

    public DateTimeOffset MutedAt { get; init; }
}

/// <summary>
/// The threads the accounts asked about unsubscribed from (ADR-0214). A muted thread silences what its comments tell, in
/// every channel: a reply, a comment on the post, a mention in a comment. A reaction, a repost, a reply post and a
/// decision of a moderator are not comments and come as before.
/// </summary>
public sealed class MutedThreads
{
    private readonly HashSet<(Guid Account, Guid Post)> _muted;

    public MutedThreads(IEnumerable<MutedThread> muted) => _muted = [.. muted.Select(m => (m.AccountId, m.PostId))];

    /// <summary>Whether a notification of the type under the post is of a thread one can unsubscribe from.</summary>
    public static bool IsOfThread(NotificationType type, Guid? postId) =>
        postId is not null
        && type is NotificationType.CommentReply or NotificationType.PostComment or NotificationType.Mention;

    /// <summary>The muted threads among those of the notifications, in one query; none when no comment is among them.</summary>
    public static async Task<MutedThreads> ReadAsync(
        NotificationsDbContext db,
        IEnumerable<(Guid Account, NotificationType Type, Guid? PostId)> notifications,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var asked = notifications.Where(n => IsOfThread(n.Type, n.PostId)).ToList();
        if (asked.Count == 0)
        {
            return new MutedThreads([]);
        }

        var accounts = asked.Select(n => n.Account).Distinct().ToList();
        var posts = asked.Select(n => n.PostId!.Value).Distinct().ToList();
        return new MutedThreads(await db.MutedThreads.AsNoTracking()
            .Where(m => accounts.Contains(m.AccountId) && posts.Contains(m.PostId))
            .ToListAsync(ct));
    }

    /// <summary>Whether the account takes no notification of the type under the post.</summary>
    public bool Silence(Guid account, NotificationType type, Guid? postId) =>
        IsOfThread(type, postId) && _muted.Contains((account, postId!.Value));
}
