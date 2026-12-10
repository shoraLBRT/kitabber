namespace Platform.Modules.Comments;

/// <summary>
/// The thread of a channel post in its discussion group (ADR-0003, Ф5; E19-04): Telegram copies every channel post into
/// the group, and the group's comments answer that copy. The copy is kept as its own record, because a message number
/// is unique within the group, not within the channel: group + copy lead to the channel's post and to the platform post
/// its guest comments go under.
/// </summary>
public sealed class GuestThread
{
    /// <summary>The discussion group.</summary>
    public string Group { get; init; } = string.Empty;

    /// <summary>The copy of the channel post in the group: the thread its comments belong to.</summary>
    public string CopyMessage { get; init; } = string.Empty;

    /// <summary>The channel the post was published in.</summary>
    public string Channel { get; init; } = string.Empty;

    /// <summary>The post in <see cref="Channel"/>.</summary>
    public string ChannelMessage { get; init; } = string.Empty;

    /// <summary>
    /// The platform post the channel's post was carried over to; <c>null</c> while it is not there yet — the copy comes to
    /// the group at once, the post may come after its files are copied (ADR-0245). Found once a comment needs it.
    /// </summary>
    public Guid? PostId { get; private set; }

    /// <summary>When the copy appeared in the group.</summary>
    public DateTimeOffset PublishedAt { get; init; }

    /// <summary>The thread of <paramref name="copy"/> in <paramref name="group"/>, a copy of the channel's post.</summary>
    public static GuestThread Of(
        string group, string copy, string channel, string channelMessage, Guid? postId, DateTimeOffset publishedAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(group);
        ArgumentException.ThrowIfNullOrWhiteSpace(copy);
        ArgumentException.ThrowIfNullOrWhiteSpace(channel);
        ArgumentException.ThrowIfNullOrWhiteSpace(channelMessage);
        if (postId == Guid.Empty)
        {
            throw new ArgumentException("A thread leads to a post.", nameof(postId));
        }

        return new GuestThread
        {
            Group = group,
            CopyMessage = copy,
            Channel = channel,
            ChannelMessage = channelMessage,
            PostId = postId,
            PublishedAt = publishedAt,
        };
    }

    /// <summary>The post of the channel's message is found: the thread's comments go under it.</summary>
    public void LeadTo(Guid postId)
    {
        if (postId == Guid.Empty)
        {
            throw new ArgumentException("A thread leads to a post.", nameof(postId));
        }

        PostId = postId;
    }
}
