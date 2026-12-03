using Microsoft.Extensions.Configuration;
using Platform.Modules.Reactions.Contracts;

namespace Platform.Modules.Reactions.IntegrationTests;

/// <summary>E10-06: the karma thresholds of actions and their settings (ADR-0185). No database.</summary>
public sealed class KarmaThresholdsTests
{
    // The reference table: karma, threshold, allowed.
    [Theory]
    [InlineData(-1, 0, false)]
    [InlineData(-100, 0, false)]
    [InlineData(0, 0, true)]
    [InlineData(5, 0, true)]
    [InlineData(0, 1, false)]
    [InlineData(9, 10, false)]
    [InlineData(10, 10, true)]
    [InlineData(-10, -10, true)]
    [InlineData(-11, -10, false)]
    public void AnActionIsAllowedFromItsThresholdUp(int karma, int threshold, bool allowed)
    {
        var thresholds = new KarmaThresholds(threshold, threshold);

        Assert.Equal(allowed, thresholds.Allows(KarmaAction.React, karma));
        Assert.Equal(allowed, thresholds.Allows(KarmaAction.CreateTopic, karma));
    }

    [Fact]
    public void ByDefaultOnlyANegativeKarmaIsRefused()
    {
        Assert.All(Enum.GetValues<KarmaAction>(), action =>
        {
            Assert.False(KarmaThresholds.Default.Allows(action, -1));
            Assert.True(KarmaThresholds.Default.Allows(action, 0));
        });
        Assert.Equal(KarmaThresholds.Default, KarmaSettings.ReadThresholds(Configuration()));
    }

    [Fact]
    public void EachActionHasItsOwnThreshold()
    {
        var thresholds = KarmaSettings.ReadThresholds(Configuration(
            (KarmaSettings.ReactThresholdKey, "-5"), (KarmaSettings.CreateTopicThresholdKey, "20")));

        Assert.Equal(new KarmaThresholds(-5, 20), thresholds);
        Assert.True(thresholds.Allows(KarmaAction.React, -5));
        Assert.False(thresholds.Allows(KarmaAction.CreateTopic, 19));
    }

    [Theory]
    [InlineData(KarmaSettings.ReactThresholdKey, "много")]
    [InlineData(KarmaSettings.ReactThresholdKey, "1.5")]
    [InlineData(KarmaSettings.CreateTopicThresholdKey, "1000001")]
    [InlineData(KarmaSettings.CreateTopicThresholdKey, "-1000001")]
    public void AnInvalidThresholdIsRefused(string key, string value) =>
        Assert.Throws<InvalidOperationException>(() => KarmaSettings.ReadThresholds(Configuration((key, value))));

    [Theory]
    [InlineData(null, 60)]
    [InlineData("0", 0)]
    [InlineData("3600", 3600)]
    public void TheIntervalOfThePassesIsRead(string? value, int seconds) =>
        Assert.Equal(
            TimeSpan.FromSeconds(seconds),
            KarmaSettings.ReadInterval(Configuration((KarmaSettings.IntervalSecondsKey, value))));

    [Theory]
    [InlineData("-1")]
    [InlineData("3601")]
    [InlineData("минута")]
    public void AnInvalidIntervalIsRefused(string value) =>
        Assert.Throws<InvalidOperationException>(
            () => KarmaSettings.ReadInterval(Configuration((KarmaSettings.IntervalSecondsKey, value))));

    private static IConfiguration Configuration(params (string Key, string? Value)[] values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value)))
            .Build();
}
