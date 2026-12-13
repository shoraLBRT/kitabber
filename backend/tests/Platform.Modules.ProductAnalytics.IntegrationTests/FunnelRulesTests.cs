namespace Platform.Modules.ProductAnalytics.IntegrationTests;

/// <summary>E17-09 (ADR-0268): which steps the API takes and how the funnels are counted.</summary>
public sealed class FunnelRulesTests
{
    private static readonly Guid _attempt = Guid.Parse("0195f3a0-0000-4000-8000-000000000001");

    [Fact]
    public void TheSignUpAndPublishingFunnelsHaveTheirStepsInOrder()
    {
        Assert.Equal(["signup", "publishing"], Funnels.All.Select(f => f.Name));
        Assert.Equal(["opened", "code-sent", "confirmed", "onboarded"], Funnels.Find("signup")!.Steps);
        Assert.Equal(["editor-opened", "draft-saved", "published"], Funnels.Find("publishing")!.Steps);
        Assert.Null(Funnels.Find("SIGNUP"));
    }

    [Fact]
    public void AStepOfAKnownFunnelWithAnAttemptIsTaken()
    {
        Assert.Empty(FunnelRules.Problems(new FunnelStepInput("signup", "code-sent", _attempt)));
        Assert.Empty(FunnelRules.Problems(new FunnelStepInput("publishing", "published", _attempt)));
    }

    [Fact]
    public void AnUnknownFunnelAStepOfAnotherFunnelOrNoAttemptIsRefused()
    {
        Assert.Equal(["funnel"], FunnelRules.Problems(new FunnelStepInput("checkout", "opened", _attempt)).Keys);
        Assert.Equal(["step"], FunnelRules.Problems(new FunnelStepInput("signup", "published", _attempt)).Keys);
        Assert.Equal(["step"], FunnelRules.Problems(new FunnelStepInput("signup", null, _attempt)).Keys);
        Assert.Equal(["attempt"], FunnelRules.Problems(new FunnelStepInput("signup", "opened", null)).Keys);
        Assert.Equal(["attempt"], FunnelRules.Problems(new FunnelStepInput("signup", "opened", Guid.Empty)).Keys);
    }

    [Fact]
    public void ThePeriodIsTheLast30DaysByDefaultAndAtMostAYear()
    {
        var today = new DateOnly(2026, 12, 13);
        Assert.Equal((new DateOnly(2026, 11, 14), today, (Dictionary<string, string[]>?)null), FunnelRules.Period(null, null, today));
        Assert.Equal(["from"], FunnelRules.Period(today, today.AddDays(-1), today).Errors!.Keys);
        Assert.Null(FunnelRules.Period(today.AddDays(-365), today, today).Errors);
        Assert.Equal(["to"], FunnelRules.Period(today.AddDays(-366), today, today).Errors!.Keys);
    }

    [Fact]
    public void AStepCountsTheAttemptsThatPassedEveryStepBeforeItAndReachedCountsAll()
    {
        var funnel = Funnels.Find("signup")!;
        var counted = FunnelRules.Count(funnel,
        [
            new(Set("opened"), 10),
            new(Set("opened", "code-sent"), 5),
            new(Set("opened", "code-sent", "confirmed", "onboarded"), 3),
            // Consent given half-way: the attempt starts at the code and is not in the funnel's chain.
            new(Set("code-sent", "confirmed"), 2),
        ]);

        Assert.Equal(
            ["opened:18/18", "code-sent:8/10", "confirmed:3/5", "onboarded:3/3"],
            counted.Steps.Select(s => $"{s.Step}:{s.Attempts}/{s.Reached}"));
    }

    [Fact]
    public void AFunnelWithNoAttemptsHasEveryStepAtZero() =>
        Assert.All(FunnelRules.Count(Funnels.Find("publishing")!, []).Steps, s => Assert.Equal((0, 0), (s.Attempts, s.Reached)));

    private static HashSet<string> Set(params string[] steps) => new(steps, StringComparer.Ordinal);
}
