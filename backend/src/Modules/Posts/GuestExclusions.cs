using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Posts.Contracts;

namespace Platform.Modules.Posts;

/// <summary>
/// What a guest does not see (E04-10, ADR-0128): the posts of the owners of hidden profiles with «показывать посты всем»
/// off, asked of the Blogs module through <see cref="IBlogDirectory"/> (from the shared cache). A signed-in reader sees them.
/// </summary>
internal sealed class GuestExclusions(IBlogDirectory blogs) : IFeedExclusionSource
{
    public Task<FeedExclusions> ForReaderAsync(Guid accountId, CancellationToken cancellationToken) =>
        Task.FromResult(FeedExclusions.None);

    public async Task<FeedExclusions> ForGuestAsync(CancellationToken cancellationToken) =>
        (await blogs.GuestPrivacyAsync(cancellationToken)).AuthorsHiddenFromGuests is { Count: > 0 } authors
            ? new FeedExclusions([], [], authors)
            : FeedExclusions.None;
}
