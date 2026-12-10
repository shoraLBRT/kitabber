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
}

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

/// <summary>The blog a channel is linked to, its owner — the author of the carried posts — and the mode of the relay.</summary>
public sealed record ChannelRelay(Guid BlogId, Guid OwnerAccountId, ChannelRelayMode Mode);
