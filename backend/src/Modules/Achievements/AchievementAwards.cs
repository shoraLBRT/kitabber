using MassTransit;
using Microsoft.EntityFrameworkCore;
using Platform.Modules.Achievements.Contracts;

namespace Platform.Modules.Achievements;

/// <summary>
/// Counts a contribution and gives what it earns (E16-14, ADR-0260). Idempotent by the keys of the tables: a subject
/// already counted counts nothing, and an achievement already held is not given again. Each one given is announced with
/// <see cref="AchievementAwarded"/>. The caller, a consumer, saves the changes and the events in its outbox together with
/// its inbox record (ADR-0005).
/// </summary>
public sealed class AchievementAwards(AchievementsDbContext db)
{
    public async Task CountAsync(
        ConsumeContext context, Guid accountId, AchievementMetric metric, Guid subjectId, DateTimeOffset occurredAt)
    {
        ArgumentNullException.ThrowIfNull(context);
        var ct = context.CancellationToken;
        if (await db.Contributions.AnyAsync(
                c => c.AccountId == accountId && c.Metric == metric && c.SubjectId == subjectId, ct))
        {
            return;
        }

        db.Contributions.Add(new Contribution
        {
            AccountId = accountId,
            Metric = metric,
            SubjectId = subjectId,
            OccurredAt = occurredAt,
        });
        var count = await db.Contributions.CountAsync(c => c.AccountId == accountId && c.Metric == metric, ct) + 1;
        var rules = await db.Achievements.AsNoTracking().Where(a => a.Metric == metric).ToListAsync(ct);
        var held = (await db.Awards.AsNoTracking()
            .Where(w => w.AccountId == accountId)
            .Select(w => w.AchievementKey)
            .ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        foreach (var key in AchievementRules.Earned(rules, metric, count, held))
        {
            db.Awards.Add(new AccountAchievement { AccountId = accountId, AchievementKey = key, AwardedAt = occurredAt });
            var title = rules.Single(r => r.Key == key).Title;
            await context.Publish(new AchievementAwarded(accountId, key, title, occurredAt), ct);
        }
    }
}
