using Platform.Modules.Blogs.Contracts;

namespace Platform.Modules.Blogs.Channels;

/// <summary>
/// An outside channel linked to a blog (FR-TG-1, ADR-0003, E19-04): the posts of the channel are carried over into the
/// blog. A channel belongs to one blog at most — its identifier is the key; a blog may have several channels. How the
/// link is made and confirmed is E19-03 (#221).
/// </summary>
public sealed class BlogChannel
{
    /// <summary>The channel in the outside service, for example the Telegram channel id; one blog per channel.</summary>
    public string Channel { get; init; } = string.Empty;

    /// <summary>The blog the channel's posts go to.</summary>
    public Guid SubsiteId { get; init; }

    /// <summary>
    /// The channel's discussion group, whose messages become guest comments (FR-TG-6); <c>null</c> without one. A group
    /// serves one channel.
    /// </summary>
    public string? DiscussionGroup { get; private set; }

    /// <summary>The public link to the channel, when it has one.</summary>
    public string? Url { get; init; }

    /// <summary>When the channel was linked.</summary>
    public DateTimeOffset LinkedAt { get; init; }

    /// <summary>What becomes of a new post of the channel (FR-TG-4, ADR-0242): the author is asked until they choose otherwise.</summary>
    public ChannelRelayMode RelayMode { get; private set; } = ChannelRelayMode.Confirm;

    /// <summary>
    /// Whether the posts carried over from the channel show the link to their original (FR-TG-5, ADR-0244): they do
    /// until the author hides it; the mark «из Telegram» stays either way.
    /// </summary>
    public bool ShowsOriginalLink { get; private set; } = true;

    /// <summary>
    /// Whether the comments of the channel's discussion group are carried over under its posts as guest comments
    /// (FR-TG-6, ADR-0245): not until the author turns them on — they are texts of people who never came to the platform
    /// (ADR-0003, question 5).
    /// </summary>
    public bool TakesGuestComments { get; private set; }

    /// <summary>A link of <paramref name="channel"/> to the blog <paramref name="subsiteId"/>.</summary>
    public static BlogChannel Link(Guid subsiteId, string channel, Uri? url, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(channel);
        if (subsiteId == Guid.Empty)
        {
            throw new ArgumentException("A channel is linked to a blog.", nameof(subsiteId));
        }

        return new BlogChannel { Channel = channel.Trim(), SubsiteId = subsiteId, Url = url?.AbsoluteUri, LinkedAt = now };
    }

    /// <summary>The author chooses what becomes of the channel's new posts.</summary>
    public void ChangeRelayMode(ChannelRelayMode mode)
    {
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode), mode, "An unknown mode of the relay.");
        }

        RelayMode = mode;
    }

    /// <summary>The author shows or hides the link to the original on the channel's posts.</summary>
    public void ChangeOriginalLink(bool shown) => ShowsOriginalLink = shown;

    /// <summary>The author turns the guest comments from the channel's discussion group on or off.</summary>
    public void ChangeGuestComments(bool taken) => TakesGuestComments = taken;

    /// <summary>The discussion group of the channel; <c>null</c> once the channel has none.</summary>
    public void ChangeDiscussionGroup(string? group) =>
        DiscussionGroup = string.IsNullOrWhiteSpace(group) ? null : group.Trim();
}

/// <summary>The limits of a linked channel, as for the sources of posts.</summary>
public static class BlogChannelRules
{
    /// <summary>The longest channel and group identifiers.</summary>
    public const int KeyMaxLength = 128;

    /// <summary>The longest link to a channel.</summary>
    public const int UrlMaxLength = 2048;
}
