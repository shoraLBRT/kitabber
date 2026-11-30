using Microsoft.Extensions.Configuration;
using Platform.Modules.Media.Loops;

namespace Platform.Modules.Media.IntegrationTests;

/// <summary>
/// E06-08 (ADR-0164): the rules of the looping videos of GIFs without a database or FFmpeg — reading the frames and the
/// delays of a GIF, the files a loop folder may serve, the limits and the FFmpeg command lines.
/// </summary>
public sealed class GifLoopRulesTests
{
    [Fact]
    public void AGifOfSeveralFramesIsAnAnimationWithTheSumOfItsDelays()
    {
        using var gif = new MemoryStream(SampleFiles.AnimatedGif(frames: 3, delay: 25, width: 320, height: 200));

        var info = GifAnimation.Read(gif);

        Assert.Equal(new GifInfo(320, 200, 3, TimeSpan.FromMilliseconds(750)), info);
        Assert.True(info!.IsAnimated);
    }

    [Fact]
    public void AGifOfOneFrameIsNoAnimation()
    {
        using var gif = new MemoryStream(SampleFiles.AnimatedGif(frames: 1));

        Assert.False(GifAnimation.Read(gif)!.IsAnimated);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void ADelayTooShortIsShownAsATenthOfASecondAsBrowsersDo(int delay)
    {
        using var gif = new MemoryStream(SampleFiles.AnimatedGif(frames: 4, delay: delay));

        Assert.Equal(TimeSpan.FromMilliseconds(400), GifAnimation.Read(gif)!.Duration);
    }

    [Fact]
    public void AGifCutShortCountsOnlyItsCompleteFrames()
    {
        var whole = SampleFiles.AnimatedGif(frames: 3);
        using var cut = new MemoryStream(whole[..^10]);

        Assert.Equal(2, GifAnimation.Read(cut)!.Frames);
    }

    [Fact]
    public void ReadingStopsAfterTheFramesAsked()
    {
        using var gif = new MemoryStream(SampleFiles.AnimatedGif(frames: 50));

        Assert.Equal(2, GifAnimation.Read(gif, stopAfterFrames: 2)!.Frames);
    }

    [Fact]
    public void AStreamThatCannotSeekIsReadAsWell()
    {
        using var gif = new ForwardOnly(SampleFiles.AnimatedGif(frames: 5));

        Assert.Equal(5, GifAnimation.Read(gif)!.Frames);
    }

    [Fact]
    public void WhatIsNotAGifOrOnlyStartsLikeOneHasNoFrames()
    {
        using var png = new MemoryStream(SampleFiles.Png());
        using var padded = new MemoryStream(SampleFiles.Gif());

        Assert.Null(GifAnimation.Read(png));
        Assert.False(GifAnimation.Read(padded)!.IsAnimated);
    }

    [Fact]
    public void ALoopFolderServesOnlyItsTwoVideos()
    {
        Assert.True(GifVideoJob.IsFileName("loop.mp4"));
        Assert.True(GifVideoJob.IsFileName("loop.webm"));
        Assert.False(GifVideoJob.IsFileName("../originals/x"));
        Assert.False(GifVideoJob.IsFileName("poster.jpg"));
        Assert.Equal(("video/mp4", "video/webm"), (GifVideoJob.ContentTypeOf("loop.mp4"), GifVideoJob.ContentTypeOf("loop.webm")));
    }

    [Fact]
    public void TheLimitsHaveDefaultsAndRefuseWhatIsNotAPositiveNumber()
    {
        var defaults = MediaSettings.ReadGifVideo(new ConfigurationBuilder().Build());
        var set = MediaSettings.ReadGifVideo(Configuration(("Media:GifVideo:MaxFrames", "10"), ("Media:GifVideo:MaxDurationSeconds", "5")));

        Assert.Equal(new GifVideoSettings(3000, TimeSpan.FromMinutes(2)), defaults);
        Assert.Equal(new GifVideoSettings(10, TimeSpan.FromSeconds(5)), set);
        Assert.Throws<InvalidOperationException>(() => MediaSettings.ReadGifVideo(Configuration(("Media:GifVideo:MaxFrames", "0"))));
        Assert.Throws<InvalidOperationException>(
            () => MediaSettings.ReadGifVideo(Configuration(("Media:GifVideo:MaxDurationSeconds", "a minute"))));
    }

    [Fact]
    public void TheMp4IsMutedH264ScaledToEvenSidesWithItsIndexFirst()
    {
        var job = new GifVideoJob("/work/source.gif", "/work/out", new GifInfo(500, 281, 20, TimeSpan.FromSeconds(2)));

        var arguments = FfmpegGifToVideo.Mp4Arguments(job);

        Assert.Equal(["-i", "/work/source.gif"], arguments.SkipWhile(a => a != "-i").Take(2));
        Assert.Contains("-an", arguments);
        Assert.Equal("libx264", After(arguments, "-c:v"));
        Assert.Equal("yuv420p", After(arguments, "-pix_fmt"));
        Assert.Equal("+faststart", After(arguments, "-movflags"));
        Assert.Equal(FfmpegGifToVideo.ScaleFilter, After(arguments, "-vf"));
        Assert.Contains("min(1280,iw)/2)*2", FfmpegGifToVideo.ScaleFilter, StringComparison.Ordinal);
        Assert.Equal(Path.Combine("/work/out", "loop.mp4"), arguments[^1]);
    }

    [Fact]
    public void TheWebmIsMutedVp9AtConstantQuality()
    {
        var job = new GifVideoJob("/work/source.gif", "/work/out", new GifInfo(500, 281, 20, TimeSpan.FromSeconds(2)));

        var arguments = FfmpegGifToVideo.WebmArguments(job);

        Assert.Contains("-an", arguments);
        Assert.Equal("libvpx-vp9", After(arguments, "-c:v"));
        Assert.Equal("0", After(arguments, "-b:v"));
        Assert.Equal("webm", After(arguments, "-f"));
        Assert.Equal(Path.Combine("/work/out", "loop.webm"), arguments[^1]);
    }

    private static string After(IReadOnlyList<string> arguments, string name) =>
        arguments[arguments.ToList().IndexOf(name) + 1];

    private static IConfiguration Configuration(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => KeyValuePair.Create(v.Key, (string?)v.Value))).Build();

    private sealed class ForwardOnly(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }
}
