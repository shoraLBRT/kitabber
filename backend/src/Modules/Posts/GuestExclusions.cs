using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Posts.Contracts;

namespace Platform.Modules.Posts;

/// <summary>
/// What the Blogs module keeps out of the feeds, asked through <see cref="IBlogDirectory"/> (from the shared cache): for
/// everyone, the posts of the topics the administration hid (E15-12, ADR-0176); for a guest also the posts of the owners
/// of hidden profiles with «показывать посты всем» off (E04-10, ADR-0128), which a signed-in reader sees.
/// </summary>
internal sealed class GuestExclusions(IBlogDirectory blogs) : IFeedExclusionSource
{
    public async Task<FeedExclusions> ForReaderAsync(Guid accountId, CancellationToken cancellationToken) =>
        await blogs.HiddenTopicsAsync(cancellationToken) is { Count: > 0 } topics
            ? new FeedExclusions([], topics, [])
            : FeedExclusions.None;

    public async Task<FeedExclusions> ForGuestAsync(CancellationToken cancellationToken)
    {
        var privacy = await blogs.GuestPrivacyAsync(cancellationToken);
        return privacy.AuthorsHiddenFromGuests.Count == 0 && privacy.HiddenTopics.Count == 0
            ? FeedExclusions.None
            : new FeedExclusions([], privacy.HiddenTopics, privacy.AuthorsHiddenFromGuests);
    }
}
