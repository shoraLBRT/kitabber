using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>
/// E17-11 (ADR-0271): the rules of the automatic summaries — which posts get one, what is sent to the provider, one
/// summary per text, the retries and the budget, the answer as shown — and the settings the workers read.
/// </summary>
public sealed class PostSummaryRulesTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 13, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void OnlyTheTitleAndThePlainTextGoToTheProvider()
    {
        var post = Post.CreateDraft(Guid.NewGuid(), Guid.NewGuid(), "  Полив в жару ", Body("Поливаем <b>вечером</b>."), _now);

        Assert.Equal("Полив в жару\n\nПоливаем вечером.", PostSummaryRules.SourceOf(post));
    }

    [Fact]
    public void APublishedPostLongerThanTheThresholdGetsASummary()
    {
        var post = Published(new string('а', 300));
        var source = PostSummaryRules.SourceOf(post);

        Assert.True(PostSummaryRules.IsEligible(post, source, 300));
        Assert.False(PostSummaryRules.IsEligible(post, source, 301));
    }

    [Fact]
    public void ADraftARepostAndAHeldPostGetNone()
    {
        var draft = Post.CreateDraft(Guid.NewGuid(), Guid.NewGuid(), null, Body(new string('а', 500)), _now);
        var held = Published(new string('а', 500));
        held.Hold(_now);
        var repost = Post.CreateRepost(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), new string('а', 500), _now);
        repost.Publish(_now);

        Assert.False(PostSummaryRules.IsEligible(draft, PostSummaryRules.SourceOf(draft), 200));
        Assert.False(PostSummaryRules.IsEligible(held, PostSummaryRules.SourceOf(held), 200));
        Assert.False(PostSummaryRules.IsEligible(repost, new string('а', 500), 200));
    }

    [Fact]
    public void ASummaryIsAskedOncePerTextAndAnEditDropsTheOldOne()
    {
        var row = AutoSummary.For(Guid.NewGuid(), _now);
        var first = PostSummaryRules.HashOf("текст");

        Assert.True(row.Request(first, _now));
        row.Claim(_now, TimeSpan.FromMinutes(1));
        row.Complete(first, "Кратко.", "fake", _now);
        Assert.False(row.Request(first, _now));
        Assert.Equal((PostSummaryStatus.Ready, "Кратко."), (row.Status, row.Text));

        Assert.True(row.Request(PostSummaryRules.HashOf("новый текст"), _now));
        Assert.Equal((PostSummaryStatus.Pending, null, 0), (row.Status, row.Text, row.Attempts));
    }

    [Fact]
    public void AnAnswerForAnOlderTextIsNotKept()
    {
        var row = AutoSummary.For(Guid.NewGuid(), _now);
        row.Request(PostSummaryRules.HashOf("старый"), _now);
        row.Request(PostSummaryRules.HashOf("новый"), _now);

        row.Complete(PostSummaryRules.HashOf("старый"), "Устарело.", "fake", _now);

        Assert.Equal((PostSummaryStatus.Pending, null), (row.Status, row.Text));
    }

    [Fact]
    public void AFailedAttemptIsRetriedWithBackoffUntilTheAttemptsAreSpent()
    {
        var row = AutoSummary.For(Guid.NewGuid(), _now);
        row.Request(PostSummaryRules.HashOf("текст"), _now);

        row.Claim(_now, TimeSpan.FromMinutes(1));
        row.Fail(_now);
        Assert.Equal((PostSummaryStatus.Pending, _now.AddMinutes(1)), (row.Status, row.DueAt));
        row.Claim(_now, TimeSpan.FromMinutes(1));
        row.Fail(_now);
        Assert.Equal(_now.AddMinutes(2), row.DueAt);
        row.Claim(_now, TimeSpan.FromMinutes(1));
        row.Fail(_now);

        Assert.Equal((PostSummaryStatus.Failed, null, PostSummaryRules.MaxAttempts), (row.Status, row.DueAt, row.Attempts));
        // The same text is not asked again; the next edit is.
        Assert.False(row.Request(PostSummaryRules.HashOf("текст"), _now));
        Assert.True(row.Request(PostSummaryRules.HashOf("правка"), _now));
    }

    [Fact]
    public void TheHourlyBudgetLimitsTheAttempts()
    {
        Assert.Equal(3, PostSummaryRules.Room(5, 2));
        Assert.Equal(0, PostSummaryRules.Room(5, 7));
        Assert.Equal(0, PostSummaryRules.Room(0, 0));
    }

    [Fact]
    public void TheAnswerIsTidiedAndCutAtAWord()
    {
        Assert.Null(PostSummaryRules.Clean("  \n "));
        Assert.Equal("Две строки.", PostSummaryRules.Clean(" Две\n\n  строки. "));
        var cut = PostSummaryRules.Clean(string.Join(' ', Enumerable.Repeat("слово", 200)))!;
        Assert.True(cut.Length <= PostSummaryRules.MaxLength + 1);
        Assert.EndsWith("слово…", cut, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheFakeProviderGivesTheFirstSentencesAndTheSameAnswerForTheSameText()
    {
        var fake = new FakeSummaryProvider();
        var text = "Первое предложение. Второе предложение. " + string.Join(". ", Enumerable.Repeat("Длинное продолжение текста", 20));

        var summary = await fake.SummarizeAsync(text, TestContext.Current.CancellationToken);

        Assert.StartsWith("Первое предложение. Второе предложение.", summary, StringComparison.Ordinal);
        Assert.True(summary.Length <= 300);
        Assert.Equal(summary, await fake.SummarizeAsync(text, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void TheSettingsDefaultToNoProviderAndRefuseValuesOutOfRange()
    {
        var defaults = PostSummarySettings.Read(Configuration());
        Assert.Equal(SummaryProviderKind.None, defaults.Provider);
        Assert.Equal(PostSummarySettings.DefaultMinLength, defaults.MinLength);

        var fake = PostSummarySettings.Read(Configuration((PostSummarySettings.ProviderKey, "fake"), (PostSummarySettings.MinLengthKey, "500")));
        Assert.Equal((SummaryProviderKind.Fake, 500), (fake.Provider, fake.MinLength));

        Assert.Throws<InvalidOperationException>(() => PostSummarySettings.Read(Configuration((PostSummarySettings.ProviderKey, "OpenAi"))));
        Assert.Throws<InvalidOperationException>(() => PostSummarySettings.Read(Configuration((PostSummarySettings.MinLengthKey, "10"))));
        Assert.Throws<InvalidOperationException>(() => PostSummarySettings.Read(Configuration((PostSummarySettings.TimeoutSecondsKey, "0"))));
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
