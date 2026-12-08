using Microsoft.EntityFrameworkCore;
using Platform.Modules.Preferences.Contracts;
using Platform.Realtime;

namespace Platform.Modules.Blogs.Profiles;

/// <summary>
/// Who sees the «онлайн» status of whom (E04-09, FR-PROFILE, ADR-0231). Both sides show their own status: whoever hid
/// theirs sees nobody's. A frozen or erased account is never online and sees nobody. Neither side blocked the other.
/// </summary>
internal sealed class PresenceRules(BlogsDbContext db, IBlockList blocks) : IPresenceRules
{
    public async Task<IReadOnlySet<PresencePair>> VisibleAsync(
        IReadOnlyCollection<PresencePair> pairs, CancellationToken cancellationToken)
    {
        Guid?[] accounts = [.. pairs.SelectMany(p => new Guid?[] { p.Viewer, p.Account }).Distinct()];
        var shows = await db.Subsites.AsNoTracking()
            .Where(s => s.Type == SubsiteType.Personal && accounts.Contains(s.OwnerAccountId))
            .Select(s => new
            {
                Account = s.OwnerAccountId!.Value,
                Shows = s.ShowOnline && s.FrozenAt == null && s.ErasedAt == null,
            })
            .ToDictionaryAsync(s => s.Account, s => s.Shows, cancellationToken);

        var blocked = new Dictionary<Guid, IReadOnlySet<Guid>>();
        var visible = new HashSet<PresencePair>();
        foreach (var pair in pairs)
        {
            // A reader whose personal blog is not made yet has chosen nothing, so the default holds.
            if (shows.GetValueOrDefault(pair.Account)
                && shows.GetValueOrDefault(pair.Viewer, true)
                && (pair.Viewer == pair.Account
                    || (!await HasBlockedAsync(pair.Account, pair.Viewer) && !await HasBlockedAsync(pair.Viewer, pair.Account))))
            {
                visible.Add(pair);
            }
        }

        return visible;

        async Task<bool> HasBlockedAsync(Guid owner, Guid account)
        {
            if (!blocked.TryGetValue(owner, out var list))
            {
                blocked[owner] = list = await blocks.BlockedByAsync(owner, cancellationToken);
            }

            return list.Contains(account);
        }
    }
}
