using Microsoft.Extensions.Configuration;
using Platform.Modules.Media.ImageChecks;
using Platform.Modules.Media.Uploads;

namespace Platform.Modules.Media.IntegrationTests;

/// <summary>
/// E15-19 (ADR-0187): the rules of the check of images for explicit content — the threshold is a setting, an image at
/// or above it is held, only a held image takes a moderator's decision, and the fake classifier reads its marker.
/// </summary>
public sealed class ImageCheckRulesTests
{
    private static readonly DateTimeOffset _at = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void TheCheckIsOffWithTheDefaultThresholdUntilConfigured()
    {
        Assert.Equal(
            new ImageCheckSettings(ImageClassifierProvider.Off, ImageCheckSettings.DefaultThreshold),
            MediaSettings.ReadImageCheck(Configure()));
    }

    [Fact]
    public void TheProviderAndTheThresholdAreSettings()
    {
        var settings = MediaSettings.ReadImageCheck(Configure(("Provider", "fake"), ("Threshold", "0.65")));

        Assert.Equal(new ImageCheckSettings(ImageClassifierProvider.Fake, 0.65), settings);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("1.5")]
    [InlineData("-0.2")]
    [InlineData("0,8")]
    [InlineData("high")]
    public void AThresholdOutsideZeroToOneStopsTheHost(string threshold)
    {
        var e = Assert.Throws<InvalidOperationException>(() => MediaSettings.ReadImageCheck(Configure(("Threshold", threshold))));

        Assert.Contains(MediaSettings.ImageCheckThresholdKey, e.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0.79, ImageCheckStatus.Passed)]
    [InlineData(0.8, ImageCheckStatus.Held)]
    [InlineData(0.97, ImageCheckStatus.Held)]
    public void AnImageAtOrAboveTheThresholdIsHeld(double score, ImageCheckStatus status)
    {
        var image = Image();

        var held = image.ImageChecked(score, 0.8, _at);

        Assert.Equal((status, status == ImageCheckStatus.Held, score, _at), (image.ImageCheck, held, image.RiskScore!.Value, image.ImageCheckedAt!.Value));
        Assert.Equal(status == ImageCheckStatus.Held, image.IsImageHidden);
    }

    [Fact]
    public void OnlyAnImageIsCheckedAndOnlyAHeldOneIsDecided()
    {
        Assert.Equal(ImageCheckStatus.Pending, Image().ImageCheck);
        Assert.Equal(ImageCheckStatus.None, MediaFile.Create(Guid.NewGuid(), FileFormats.Pdf, 10, "k", "a.pdf", _at).ImageCheck);

        var passed = Image();
        passed.ImageChecked(0.1, 0.8, _at);
        Assert.False(passed.ImageReviewed(approved: false, _at));
        Assert.Equal(ImageCheckStatus.Passed, passed.ImageCheck);

        var approved = Image();
        approved.ImageChecked(0.9, 0.8, _at);
        Assert.True(approved.ImageReviewed(approved: true, _at));
        Assert.Equal((ImageCheckStatus.Approved, false), (approved.ImageCheck, approved.IsImageHidden));
        Assert.False(approved.ImageReviewed(approved: false, _at));

        var rejected = Image();
        rejected.ImageChecked(0.9, 0.8, _at);
        Assert.True(rejected.ImageReviewed(approved: false, _at));
        Assert.Equal((ImageCheckStatus.Rejected, true), (rejected.ImageCheck, rejected.IsImageHidden));
    }

    [Fact]
    public async Task TheFakeClassifierReadsItsMarker()
    {
        var classifier = new FakeImageClassifier();

        Assert.Equal(0.93, await ScoreAsync(classifier, FakeImageClassifier.Marked(SampleFiles.Png(), 93)));
        Assert.Equal(0.05, await ScoreAsync(classifier, FakeImageClassifier.Marked(SampleFiles.Png(), 5)));
        Assert.Equal(FakeImageClassifier.DefaultScore, await ScoreAsync(classifier, SampleFiles.Png()));
        classifier.FailuresLeft = 1;
        await Assert.ThrowsAsync<IOException>(() => ScoreAsync(classifier, SampleFiles.Png()));
        Assert.Equal(FakeImageClassifier.DefaultScore, await ScoreAsync(classifier, SampleFiles.Png()));
        Assert.Equal(5, classifier.Calls);
    }

    private static async Task<double> ScoreAsync(FakeImageClassifier classifier, byte[] image)
    {
        using var content = new MemoryStream(image);
        return await classifier.ScoreAsync(content, FileFormats.Png.ContentType, Ct);
    }

    private static MediaFile Image() => MediaFile.Create(Guid.NewGuid(), FileFormats.Png, 10, "k", "a.png", _at);

    private static IConfiguration Configure(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>("Media:ImageCheck:" + v.Key, v.Value)))
            .Build();
}
