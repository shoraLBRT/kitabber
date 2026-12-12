namespace Platform.Modules.Achievements.IntegrationTests;

/// <summary>E16-14 (ADR-0260): the rules are data — what a count earns follows the rows, not code.</summary>
public sealed class AchievementRulesTests
{
    private static readonly HashSet<string> _none = new(StringComparer.Ordinal);

    [Fact]
    public void TheFirstPostEarnsTheFirstArticleOnly()
    {
        Assert.Equal(["first-post"], AchievementRules.Earned(Achievement.Defaults, AchievementMetric.PostsPublished, 1, _none));
    }

    [Fact]
    public void ACountPastSeveralThresholdsEarnsThemAllInTheShowcasesOrder()
    {
        Assert.Equal(
            ["first-post", "posts-10"],
            AchievementRules.Earned(Achievement.Defaults, AchievementMetric.PostsPublished, 12, _none));
    }

    [Fact]
    public void AHeldAchievementIsNotEarnedAgain()
    {
        var held = new HashSet<string>(["first-post"], StringComparer.Ordinal);

        Assert.Empty(AchievementRules.Earned(Achievement.Defaults, AchievementMetric.PostsPublished, 5, held));
    }

    [Fact]
    public void ARuleCountsOnlyItsOwnMetric()
    {
        Assert.Equal(
            ["first-comment"],
            AchievementRules.Earned(Achievement.Defaults, AchievementMetric.CommentsWritten, 1, _none));
        Assert.Empty(AchievementRules.Earned(Achievement.Defaults, AchievementMetric.SubscribersGained, 0, _none));
    }

    [Fact]
    public void ANewRowIsANewRuleAndARetiredOneIsNotGiven()
    {
        Achievement[] rules =
        [
            new() { Key = "posts-3", Title = "Три поста", Description = "—", Metric = AchievementMetric.PostsPublished, Threshold = 3 },
            new() { Key = "old", Title = "Старая", Description = "—", Metric = AchievementMetric.PostsPublished, Threshold = 1, Enabled = false },
            new() { Key = "broken", Title = "Ноль", Description = "—", Metric = AchievementMetric.PostsPublished, Threshold = 0 },
        ];

        Assert.Empty(AchievementRules.Earned(rules, AchievementMetric.PostsPublished, 2, _none));
        Assert.Equal(["posts-3"], AchievementRules.Earned(rules, AchievementMetric.PostsPublished, 3, _none));
    }

    [Fact]
    public void TheStarterSetHasUniqueKeysAndNothingForSale()
    {
        Assert.Equal(Achievement.Defaults.Count, Achievement.Defaults.Select(a => a.Key).Distinct(StringComparer.Ordinal).Count());
        Assert.All(Achievement.Defaults, a => Assert.True(a.Threshold >= 1 && a.Enabled));
    }
}
