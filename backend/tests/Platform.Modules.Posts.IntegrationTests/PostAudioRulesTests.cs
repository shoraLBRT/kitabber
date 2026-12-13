using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>
/// E17-12 (ADR-0272): the rules of the readings of posts aloud — which posts are read, one reading per text, the file a
/// change drops, the retries — the fake provider's file and the settings the workers read.
/// </summary>
public sealed class PostAudioRulesTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 13, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void APublishedPostBetweenTheLimitsIsRead()
    {
        var post = Published(new string('а', 300));
        var source = PostAudioRules.SourceOf(post);

        Assert.True(PostAudioRules.IsEligible(post, source, 300, 300));
        Assert.False(PostAudioRules.IsEligible(post, source, 301, 1000));
        Assert.False(PostAudioRules.IsEligible(post, source, 200, 299));
        var draft = Post.CreateDraft(Guid.NewGuid(), Guid.NewGuid(), null, Body(new string('а', 500)), _now);
        Assert.False(PostAudioRules.IsEligible(draft, PostAudioRules.SourceOf(draft), 200, 1000));
    }

    [Fact]
    public void AReadingIsMadeOncePerTextAndAnEditDropsTheOldFile()
    {
        var row = PostAudio.For(Guid.NewGuid(), _now);
        var first = PostAudioRules.HashOf("текст");
        var media = Guid.NewGuid();

        Assert.Null(row.Request(first, _now));
        row.Claim(_now, TimeSpan.FromMinutes(1));
        Assert.True(row.Complete(first, media, "fake", "alena", _now));
        Assert.Null(row.Request(first, _now));
        Assert.Equal((PostAudioStatus.Ready, media, "alena"), (row.Status, row.MediaId, row.Voice));

        Assert.Equal(media, row.Request(PostAudioRules.HashOf("новый текст"), _now));
        Assert.Equal((PostAudioStatus.Pending, null, 0), (row.Status, row.MediaId, row.Attempts));
    }

    [Fact]
    public void AFileForAnOlderTextOrATurnedOffReadingIsNotKept()
    {
        var row = PostAudio.For(Guid.NewGuid(), _now);
        row.Request(PostAudioRules.HashOf("старый"), _now);
        row.Request(PostAudioRules.HashOf("новый"), _now);

        Assert.False(row.Complete(PostAudioRules.HashOf("старый"), Guid.NewGuid(), "fake", string.Empty, _now));
        row.Switch(false, _now);
        Assert.False(row.Complete(PostAudioRules.HashOf("новый"), Guid.NewGuid(), "fake", string.Empty, _now));
        Assert.Equal((PostAudioStatus.Pending, null), (row.Status, row.MediaId));
    }

    [Fact]
    public void ClearingDropsTheFileOnce()
    {
        var row = PostAudio.For(Guid.NewGuid(), _now);
        var hash = PostAudioRules.HashOf("текст");
        var media = Guid.NewGuid();
        row.Request(hash, _now);
        row.Complete(hash, media, "fake", string.Empty, _now);

        Assert.Equal(media, row.Clear(_now));
        Assert.Null(row.Clear(_now));
        Assert.Equal((PostAudioStatus.None, null, null), (row.Status, row.MediaId, row.SourceHash));
    }

    [Fact]
    public void AFailedAttemptIsRetriedWithBackoffUntilTheAttemptsAreSpent()
    {
        var row = PostAudio.For(Guid.NewGuid(), _now);
        row.Request(PostAudioRules.HashOf("текст"), _now);

        row.Claim(_now, TimeSpan.FromMinutes(1));
        row.Fail(_now);
        Assert.Equal((PostAudioStatus.Pending, _now.AddMinutes(1)), (row.Status, row.DueAt));
        row.Claim(_now, TimeSpan.FromMinutes(1));
        row.Fail(_now);
        row.Claim(_now, TimeSpan.FromMinutes(1));
        row.Fail(_now);

        Assert.Equal((PostAudioStatus.Failed, null, PostAudioRules.MaxAttempts), (row.Status, row.DueAt, row.Attempts));
    }

    [Fact]
    public async Task TheFakeProviderGivesOneSecondOfSilenceAsAWavFile()
    {
        var audio = await new FakeSpeechProvider().SynthesizeAsync("Текст", string.Empty, TestContext.Current.CancellationToken);

        Assert.Equal(44 + 8000, audio.Content.Length);
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(audio.Content, 0, 4));
        Assert.Equal("WAVE", System.Text.Encoding.ASCII.GetString(audio.Content, 8, 4));
        Assert.Equal(audio.Content.Length - 8, BitConverter.ToInt32(audio.Content, 4));
        Assert.All(audio.Content[44..], b => Assert.Equal(0x80, b));
    }

    [Fact]
    public void ThePlayerTakesTheFileFromTheAudioRoute()
    {
        var media = Guid.Parse("0193b3a0-0000-7000-8000-000000000001");

        Assert.Equal("/api/v1/media/0193b3a0-0000-7000-8000-000000000001/audio", PostAudioRules.PathOf(media));
    }

    [Fact]
    public void TheSettingsDefaultToNoProviderAndRefuseValuesOutOfRange()
    {
        var defaults = PostAudioSettings.Read(Configuration());
        Assert.Equal(SpeechProviderKind.None, defaults.Provider);
        Assert.Equal((PostAudioSettings.DefaultMinLength, PostAudioSettings.DefaultMaxLength, string.Empty), (defaults.MinLength, defaults.MaxLength, defaults.Voice));

        var fake = PostAudioSettings.Read(Configuration(
            (PostAudioSettings.ProviderKey, "fake"), (PostAudioSettings.MinLengthKey, "500"), (PostAudioSettings.VoiceKey, " alena ")));
        Assert.Equal((SpeechProviderKind.Fake, 500, "alena"), (fake.Provider, fake.MinLength, fake.Voice));

        Assert.Throws<InvalidOperationException>(() => PostAudioSettings.Read(Configuration((PostAudioSettings.ProviderKey, "Cloud"))));
        Assert.Throws<InvalidOperationException>(() => PostAudioSettings.Read(Configuration((PostAudioSettings.MinLengthKey, "10"))));
        Assert.Throws<InvalidOperationException>(() => PostAudioSettings.Read(Configuration(
            (PostAudioSettings.MinLengthKey, "5000"), (PostAudioSettings.MaxLengthKey, "4000"))));
        Assert.Throws<InvalidOperationException>(() => PostAudioSettings.Read(Configuration((PostAudioSettings.VoiceKey, new string('v', 65)))));
        Assert.Throws<InvalidOperationException>(() => PostAudioSettings.Read(Configuration((PostAudioSettings.TimeoutSecondsKey, "0"))));
    }

    private static IConfiguration Configuration(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value)))
            .Build();

    private static Post Published(string text)
    {
        var post = Post.CreateDraft(Guid.NewGuid(), Guid.NewGuid(), null, Body(text), _now);
        post.Publish(_now);
        return post;
    }

    private static string Body(string text) =>
        $$$"""{"version": 1, "blocks": [{"id": "p1", "type": "paragraph", "data": {"text": {{{JsonSerializer.Serialize(text)}}}}}]}""";
}
