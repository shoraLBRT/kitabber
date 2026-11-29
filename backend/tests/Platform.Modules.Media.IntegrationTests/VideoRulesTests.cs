using Platform.Modules.Media.Videos;

namespace Platform.Modules.Media.IntegrationTests;

/// <summary>
/// E06-06 (ADR-0135): the rules of transcoding without a database or FFmpeg — the qualities a source gets, the master
/// playlist, the files a video folder may serve, the state of a video's processing and the FFmpeg command lines.
/// </summary>
public sealed class VideoRulesTests
{
    private static readonly DateTimeOffset _at = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void AFullHdSourceGetsThreeQualitiesSmallestFirst()
    {
        var qualities = VideoLadder.For(new VideoProbe(1920, 1080, TimeSpan.FromMinutes(1)));

        Assert.Equal(["360p", "720p", "1080p"], qualities.Select(q => q.Name));
        Assert.Equal((640, 360), (qualities[0].Width, qualities[0].Height));
        Assert.Equal((1280, 720), (qualities[1].Width, qualities[1].Height));
        Assert.Equal((1920, 1080), (qualities[2].Width, qualities[2].Height));
        Assert.True(qualities[0].Bandwidth < qualities[1].Bandwidth && qualities[1].Bandwidth < qualities[2].Bandwidth);
    }

    [Fact]
    public void ASourceIsNeverEnlarged()
    {
        var qualities = VideoLadder.For(new VideoProbe(1280, 720, TimeSpan.FromSeconds(5)));

        Assert.Equal(["360p", "720p"], qualities.Select(q => q.Name));
    }

    [Fact]
    public void APortraitVideoIsLadderedByItsShorterSide()
    {
        var qualities = VideoLadder.For(new VideoProbe(1080, 1920, TimeSpan.FromSeconds(5)));

        Assert.Equal(["360p", "720p", "1080p"], qualities.Select(q => q.Name));
        Assert.Equal((360, 640), (qualities[0].Width, qualities[0].Height));
    }

    [Fact]
    public void ASourceSmallerThanTheLowestQualityKeepsItsOwnEvenSize()
    {
        var quality = Assert.Single(VideoLadder.For(new VideoProbe(321, 241, TimeSpan.FromSeconds(5))));

        Assert.Equal(("240p", 320, 240), (quality.Name, quality.Width, quality.Height));
    }

    [Fact]
    public void TheMasterPlaylistListsEveryQualityWithItsBandwidthAndSize()
    {
        var playlist = VideoLadder.MasterPlaylist(VideoLadder.For(new VideoProbe(1280, 720, TimeSpan.FromSeconds(5))));

        Assert.StartsWith("#EXTM3U\n", playlist, StringComparison.Ordinal);
        Assert.Contains("#EXT-X-STREAM-INF:BANDWIDTH=896000,RESOLUTION=640x360,NAME=\"360p\"\n360p.m3u8\n", playlist, StringComparison.Ordinal);
        Assert.Contains("#EXT-X-STREAM-INF:BANDWIDTH=2928000,RESOLUTION=1280x720,NAME=\"720p\"\n720p.m3u8\n", playlist, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("master.m3u8", true)]
    [InlineData("720p_000.ts", true)]
    [InlineData("poster.jpg", true)]
    [InlineData("../originals/x.ts", false)]
    [InlineData("source", false)]
    [InlineData("Master.m3u8", false)]
    [InlineData("a.mp4", false)]
    [InlineData(null, false)]
    public void OnlyPlaylistsSegmentsAndThePosterAreServed(string? name, bool served) =>
        Assert.Equal(served, VideoLadder.IsFileName(name));

    [Fact]
    public void ProgressOnlyMovesOnAndReaches100OnlyWhenReady()
    {
        var video = MediaVideo.Queue(Guid.NewGuid(), Guid.NewGuid(), _at);
        Assert.False(video.Report(10, _at));

        video.Start(_at);
        Assert.True(video.Report(40, _at));
        Assert.False(video.Report(30, _at));
        Assert.True(video.Report(150, _at));
        Assert.Equal(99, video.Progress);

        video.Complete("videos/abc", ["360p"], _at);
        Assert.Equal((VideoStatus.Ready, 100, 1), (video.Status, video.Progress, video.Attempts));
        Assert.Throws<InvalidOperationException>(() => video.Start(_at));
    }

    [Fact]
    public void EachStartIsAnAttemptAndAFailureIsFinal()
    {
        var video = MediaVideo.Queue(Guid.NewGuid(), Guid.NewGuid(), _at);
        video.Start(_at);
        video.Report(50, _at);
        video.Start(_at);
        Assert.Equal((2, 0), (video.Attempts, video.Progress));

        video.Fail(MediaVideo.ProcessingFailure, _at);
        var state = VideoState.Of(video);
        Assert.Equal(("failed", "video_processing_failed"), (state.Status, state.Failure));
        Assert.Null(state.PlaylistUrl);
        Assert.True(video.IsFinished);
    }

    [Fact]
    public void AReadyVideoShowsItsPlaylistAndPosterAsPathsOfTheApi()
    {
        var id = Guid.NewGuid();
        var video = MediaVideo.Queue(id, Guid.NewGuid(), _at);
        video.Start(_at);
        video.Describe(1280, 720, TimeSpan.FromMilliseconds(12_345));
        video.Complete("videos/abc", ["360p", "720p"], _at);

        var state = VideoState.Of(video);

        Assert.Equal($"/api/v1/media/{id}/video/master.m3u8", state.PlaylistUrl);
        Assert.Equal($"/api/v1/media/{id}/video/poster.jpg", state.PosterUrl);
        Assert.Equal(12.345, state.DurationSeconds);
        Assert.Equal(["360p", "720p"], state.Qualities);
    }

    [Fact]
    public void FfmpegMakesAVodHlsPlaylistOfTheQualitysSize()
    {
        var job = new VideoJob("/work/source", "/work/out", VideoLadder.For(new VideoProbe(1280, 720, TimeSpan.FromSeconds(30))),
            new VideoProbe(1280, 720, TimeSpan.FromSeconds(30)));

        var args = FfmpegVideoTranscoder.TranscodeArguments(job, job.Qualities[1]);

        Assert.Equal("/work/source", args[args.ToList().IndexOf("-i") + 1]);
        Assert.Contains("scale=1280:720", args);
        Assert.Contains("libx264", args);
        Assert.Contains("vod", args);
        Assert.Contains("2800k", args);
        Assert.Contains("pipe:1", args);
        Assert.EndsWith("720p.m3u8", args[^1], StringComparison.Ordinal);

        var poster = FfmpegVideoTranscoder.PosterArguments(job);
        Assert.Equal("3", poster[poster.ToList().IndexOf("-ss") + 1]);
        Assert.EndsWith(VideoJob.PosterFileName, poster[^1], StringComparison.Ordinal);
    }

    [Fact]
    public void TheProbeReadsTheSizeAsShownAndTheDuration()
    {
        var rotated = FfmpegVideoTranscoder.ParseProbe(
            """{"streams":[{"width":1920,"height":1080,"side_data_list":[{"rotation":-90}]}],"format":{"duration":"12.5"}}""");
        var plain = FfmpegVideoTranscoder.ParseProbe("""{"streams":[{"width":640,"height":480}],"format":{"duration":"3.0"}}""");

        Assert.Equal(new VideoProbe(1080, 1920, TimeSpan.FromSeconds(12.5)), rotated);
        Assert.Equal(new VideoProbe(640, 480, TimeSpan.FromSeconds(3)), plain);
        Assert.Null(FfmpegVideoTranscoder.ParseProbe("""{"streams":[],"format":{"duration":"3.0"}}"""));
        Assert.Null(FfmpegVideoTranscoder.ParseProbe("not json"));
    }
}
