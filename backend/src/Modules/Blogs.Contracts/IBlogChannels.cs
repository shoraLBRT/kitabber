namespace Platform.Modules.Blogs.Contracts;

/// <summary>
/// Which blog an outside channel is linked to (FR-TG-1, ADR-0238), for the workers that carry its posts over: a channel
/// without a blog — never linked or unlinked — is not carried over.
/// </summary>
public interface IBlogChannels
{
    /// <summary>The blog <paramref name="channel"/> is linked to, or <c>null</c>.</summary>
    Task<Guid?> BlogOfAsync(string channel, CancellationToken cancellationToken);
}
