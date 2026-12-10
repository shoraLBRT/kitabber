namespace Platform.Modules.Blogs.Contracts;

/// <summary>
/// Which blog an outside channel is linked to (FR-TG-1, ADR-0238), for the workers that carry its posts over: a channel
/// without a blog — never linked or unlinked — is not carried over.
/// </summary>
public interface IBlogChannels
{
    /// <summary>The blog <paramref name="channel"/> is linked to, or <c>null</c>.</summary>
    Task<Guid?> BlogOfAsync(string channel, CancellationToken cancellationToken);

    /// <summary>
    /// Where the new posts of <paramref name="channel"/> go and how (FR-TG-4, ADR-0242); <c>null</c> when the channel is
    /// not linked or its blog has no owner.
    /// </summary>
    Task<ChannelRelay?> RelayOfAsync(string channel, CancellationToken cancellationToken);

    /// <summary>
    /// Whether the comments of <paramref name="channel"/>'s discussion group become guest comments (FR-TG-6, ADR-0245):
    /// <c>false</c> when the channel is not linked or its author has not turned them on.
    /// </summary>
    Task<bool> TakesGuestCommentsAsync(string channel, CancellationToken cancellationToken);

    /// <summary>
    /// The channels of the blogs of <paramref name="ownerAccountId"/> whose author turned the announcements of posts on
    /// (FR-TG-8, ADR-0257), in the order they were linked; none when no channel is linked.
    /// </summary>
    Task<IReadOnlyList<AnnouncedChannel>> AnnouncingChannelsAsync(Guid ownerAccountId, CancellationToken cancellationToken);
}

/// <summary>A channel the author announces their posts in (FR-TG-8, ADR-0257) and its public link, when it has one.</summary>
public sealed record AnnouncedChannel(string Channel, string? Url);

/// <summary>What becomes of a new post of a linked channel (FR-TG-4, ADR-0242).</summary>
public enum ChannelRelayMode
{
    /// <summary>The author is offered the post and publishes, edits or skips it (the default).</summary>
    Confirm,

    /// <summary>The post is published by itself, through the checks of any publication.</summary>
    Auto,

    /// <summary>Nothing happens.</summary>
    Off,
}

/// <summary>
/// Where a new post of a linked channel goes, its author — the owner of the linked blog — the mode of the relay and which
/// posts are carried at all (FR-TG-7, ADR-0249). <paramref name="BlogId"/> is the topic the author chose, or the linked
/// blog itself.
/// </summary>
public sealed record ChannelRelay(Guid BlogId, Guid OwnerAccountId, ChannelRelayMode Mode, ChannelFilter? Filter = null)
{
    /// <summary>The filter of the channel: <see cref="ChannelFilter.None"/> when none is set.</summary>
    public ChannelFilter Filters => Filter ?? ChannelFilter.None;
}

/// <summary>The kinds of a channel's post a filter lets through (FR-TG-7, ADR-0249): a post is of one kind.</summary>
[Flags]
public enum ChannelContentKinds
{
    /// <summary>Nothing: not a valid filter.</summary>
    None = 0,

    /// <summary>Text only, block markup among it.</summary>
    Text = 1,

    /// <summary>Photos, with or without text.</summary>
    Photo = 2,

    /// <summary>Videos, animations and round videos.</summary>
    Video = 4,

    /// <summary>A poll.</summary>
    Poll = 8,

    /// <summary>Files, audio, voice messages and stickers.</summary>
    File = 16,

    /// <summary>Every kind: the default.</summary>
    All = Text | Photo | Video | Poll | File,
}

/// <summary>
/// Which new posts of a channel are carried over (FR-TG-7, ADR-0249): those with <paramref name="Hashtag"/> (without
/// <c>#</c>, in lower case; <c>null</c> — any), of one of <paramref name="Kinds"/>, whose text is at least
/// <paramref name="MinLength"/> characters long.
/// </summary>
public sealed record ChannelFilter(string? Hashtag, ChannelContentKinds Kinds, int MinLength)
{
    /// <summary>Every post passes: a freshly linked channel.</summary>
    public static ChannelFilter None { get; } = new(null, ChannelContentKinds.All, 0);
}
