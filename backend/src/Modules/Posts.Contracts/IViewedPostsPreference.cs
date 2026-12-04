namespace Platform.Modules.Posts.Contracts;

/// <summary>
/// Whether a reader hides the posts they already opened from the feeds (E08-10, FR-FEED, ADR-0195): the setting
/// «Скрывать просмотренные» of the section «Ленты». The Preferences module keeps the setting and implements it; the
/// history of opened posts stays in the Posts module. With no implementation registered, nothing is hidden.
/// </summary>
public interface IViewedPostsPreference
{
    /// <summary>Whether <paramref name="accountId"/> hides the posts they opened from the feeds.</summary>
    Task<bool> HidesViewedAsync(Guid accountId, CancellationToken cancellationToken);
}
