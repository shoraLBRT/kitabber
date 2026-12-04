using Microsoft.EntityFrameworkCore;
using Platform.Modules.Posts.Contracts;

namespace Platform.Modules.Preferences;

/// <summary>
/// «Скрывать просмотренные» of the section «Ленты» for the feeds of the Posts module (E08-10, ADR-0195): one read of
/// the account's row by its key; an account without a row has the default, off.
/// </summary>
internal sealed class ViewedPostsPreference(PreferencesDbContext db) : IViewedPostsPreference
{
    public async Task<bool> HidesViewedAsync(Guid accountId, CancellationToken cancellationToken) =>
        await db.AccountPreferences.AsNoTracking()
            .Where(p => p.AccountId == accountId)
            .Select(p => (bool?)p.HideViewed)
            .FirstOrDefaultAsync(cancellationToken) ?? false;
}
