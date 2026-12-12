namespace Platform.Modules.Achievements;

/// <summary>Which rules a count earns (ADR-0260): pure, so the rules are tested without a database.</summary>
public static class AchievementRules
{
    /// <summary>
    /// The keys of the enabled rules of <paramref name="metric"/> whose threshold <paramref name="count"/> reaches and
    /// that the account does not hold yet, in the showcase's order. A count past several thresholds earns them all, so
    /// a rule added later is caught up by the next contribution.
    /// </summary>
    public static IReadOnlyList<string> Earned(
        IEnumerable<Achievement> rules, AchievementMetric metric, int count, IReadOnlySet<string> held)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(held);
        return
        [
            .. rules
                .Where(r => r.Enabled && r.Metric == metric && r.Threshold >= 1 && r.Threshold <= count && !held.Contains(r.Key))
                .OrderBy(r => r.Position)
                .ThenBy(r => r.Key, StringComparer.Ordinal)
                .Select(r => r.Key),
        ];
    }
}
