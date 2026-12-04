namespace Platform.Modules.Moderation.IntegrationTests;

/// <summary>E15-14 (ADR-0199): the period of the platform's metrics and the median of the reaction time.</summary>
public sealed class PlatformMetricsRulesTests
{
    private static readonly DateOnly _today = new(2026, 12, 4);

    [Fact]
    public void WithoutBoundsThePeriodIsTheLastThirtyDaysUpToToday()
    {
        var (from, to, errors) = PlatformMetrics.Period(null, null, _today);
        Assert.Null(errors);
        Assert.Equal((new DateOnly(2026, 11, 5), _today), (from, to));
    }

    [Fact]
    public void AMissingBoundIsTakenFromTheOther()
    {
        Assert.Equal(
            (new DateOnly(2026, 10, 2), new DateOnly(2026, 10, 31)),
            Bounds(PlatformMetrics.Period(null, new DateOnly(2026, 10, 31), _today)));
        Assert.Equal(
            (new DateOnly(2026, 12, 1), _today), Bounds(PlatformMetrics.Period(new DateOnly(2026, 12, 1), null, _today)));
    }

    [Fact]
    public void OneDayAndAYearOf366DaysAreValid()
    {
        Assert.Null(PlatformMetrics.Period(_today, _today, _today).Errors);
        Assert.Null(PlatformMetrics.Period(_today.AddDays(-365), _today, _today).Errors);
    }

    [Fact]
    public void AReversedOrTooLongPeriodNamesItsField()
    {
        Assert.Contains("from", PlatformMetrics.Period(_today, _today.AddDays(-1), _today).Errors!.Keys);
        Assert.Contains("to", PlatformMetrics.Period(_today.AddDays(-366), _today, _today).Errors!.Keys);
        Assert.Contains("from", PlatformMetrics.Period(_today.AddDays(1), null, _today).Errors!.Keys);
    }

    [Fact]
    public void TheMedianIsTheMiddleOrTheMeanOfTheTwoMiddles()
    {
        Assert.Null(PlatformMetrics.Median([]));
        Assert.Equal(60, PlatformMetrics.Median([600, 60, 10]));
        Assert.Equal(35, PlatformMetrics.Median([10, 60, 600, 0.5]));
        Assert.Equal(2, PlatformMetrics.Median([1, 2]));
    }

    private static (DateOnly From, DateOnly To) Bounds((DateOnly From, DateOnly To, IDictionary<string, string[]>? Errors) p)
    {
        Assert.Null(p.Errors);
        return (p.From, p.To);
    }
}
