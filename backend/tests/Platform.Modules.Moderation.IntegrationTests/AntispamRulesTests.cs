using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Posts;

namespace Platform.Modules.Moderation.IntegrationTests;

/// <summary>E15-08 (ADR-0172) without a database: normalization, the matching of the lists and the thresholds.</summary>
public sealed class AntispamRulesTests
{
    [Theory]
    [InlineData("КАЗИИИНО", "казино")]
    [InlineData("Ёлка", "елка")]
    [InlineData("kaзинo", "казино")]
    [InlineData("3apa6oтoк", "зара6оток")]
    [InlineData("сТаВкИ", "ставки")]
    public void TextIsNormalizedOneWay(string text, string expected) =>
        Assert.Equal(expected, SpamText.Normalize(text));

    [Fact]
    public void AStopEntryMatchesWordsInARowAndAStarTheStartOfTheLastWord()
    {
        var words = SpamText.Words("Лучшие СТАВКИ на спорт: kaзинo онлайн!");

        Assert.True(SpamText.Contains(words, SpamText.NormalizeEntry(SpamLists.StopWord, "казино онлайн")!));
        Assert.True(SpamText.Contains(words, SpamText.NormalizeEntry(SpamLists.StopWord, "ставк*")!));
        Assert.False(SpamText.Contains(words, SpamText.NormalizeEntry(SpamLists.StopWord, "ставк")!));
        Assert.False(SpamText.Contains(words, SpamText.NormalizeEntry(SpamLists.StopWord, "онлайн казино")!));
        Assert.False(SpamText.Contains(SpamText.Words("Подказиное"), "казино"));
        Assert.Equal("казино онлайн", SpamText.NormalizeEntry(SpamLists.StopWord, "  Казино,  ОНЛАЙН "));
        Assert.Equal("ставк*", SpamText.NormalizeEntry(SpamLists.StopWord, "Ставк*"));
        Assert.Null(SpamText.NormalizeEntry(SpamLists.StopWord, " *** "));
    }

    [Theory]
    [InlineData("Spam.Example", "spam.example")]
    [InlineData("https://www.spam.example/path?x=1", "spam.example")]
    [InlineData("spam.example:8080", "spam.example")]
    [InlineData("пример.рф", "xn--e1afmkfd.xn--p1ai")]
    [InlineData("localhost", null)]
    [InlineData("не домен", null)]
    public void DomainsAreKeptAsHosts(string value, string? expected) =>
        Assert.Equal(expected, SpamText.NormalizeDomain(value));

    [Fact]
    public void ADomainMatchesItselfAndItsSubdomainsInLinksAndInTheText()
    {
        var hosts = SpamText.Hosts("Заходите на promo.SPAM.example/x и пишите", ["https://cdn.other.example/a.png"]);

        Assert.Contains("promo.spam.example", hosts);
        Assert.Contains("cdn.other.example", hosts);
        Assert.True(SpamText.IsWithin("promo.spam.example", "spam.example"));
        Assert.True(SpamText.IsWithin("spam.example", "spam.example"));
        Assert.False(SpamText.IsWithin("notspam.example", "spam.example"));
    }

    [Fact]
    public void ListsMatchWithTheirOwnKindAndBuiltInShortenersNeedNoEntry()
    {
        var snapshot = new SpamListSnapshot(
            new Dictionary<string, string[]>
            {
                [SpamLists.StopWord] = ["казино"],
                [SpamLists.SpamDomain] = ["spam.example"],
                [SpamLists.Shortener] = ["short.example"],
            },
            new Dictionary<string, string>());

        var matched = SpamText.Matches(
            snapshot,
            SpamText.Words("Казино тут"),
            SpamText.Hosts("bit.ly/abc и x.spam.example, s.short.example/1", []));

        Assert.Equal(
            [(SpamLists.Shortener, "bit.ly"), (SpamLists.Shortener, "short.example"), (SpamLists.SpamDomain, "spam.example"),
                (SpamLists.StopWord, "казино")],
            matched.Order());
        Assert.Empty(SpamText.Matches(snapshot, SpamText.Words("Обычный текст"), SpamText.Hosts("example.org", [])));
        Assert.Equal(SpamActions.Review, snapshot.ActionOf(SpamLists.StopWord));
        Assert.Equal(SpamActions.Reject, snapshot.ActionOf(SpamLists.SpamDomain));
        Assert.Equal(SpamActions.Review, snapshot.ActionOf(SpamLists.Shortener));
    }

    [Fact]
    public void TheFingerprintIgnoresCaseLookalikesAndPunctuation()
    {
        var first = SpamText.Fingerprint(SpamText.Words("Купите слона, срочно!"));
        var second = SpamText.Fingerprint(SpamText.Words("КУПИТЕ  слoна срочно"));

        Assert.Equal(first, second);
        Assert.Equal("купите слона срочно".Length, first.Length);
    }

    [Fact]
    public void ThePostGivesItsInlineLinksAndTheAddressesOfLinkAndEmbedBlocks()
    {
        var body = JsonNode.Parse("""
            {"version": 1, "blocks": [
              {"id": "p", "type": "paragraph", "data": {"text": "Вот <a href=\"https://a.example/x?y=1&amp;z=2\">тут</a>"}},
              {"id": "l", "type": "link", "data": {"url": "https://b.example/"}},
              {"id": "e", "type": "embed", "data": {"service": "youtube", "url": "https://www.youtube.com/watch?v=1"}}
            ]}
            """)!.AsObject();

        Assert.Equal(
            ["https://a.example/x?y=1&z=2", "https://b.example/", "https://www.youtube.com/watch?v=1"],
            PostSpam.Links(body));
    }

    [Fact]
    public void ThresholdsHaveDefaultsAndLimits()
    {
        Assert.Equal(AntispamLimits.Default, AntispamSettings.ReadLimits(Configuration()));
        Assert.Equal(TimeSpan.FromMinutes(60), AntispamLimits.Default.Kept);
        Assert.Equal(
            new AntispamLimits(5, 4, 30, 20),
            AntispamSettings.ReadLimits(Configuration(
                (AntispamSettings.DuplicateWindowMinutesKey, "5"),
                (AntispamSettings.CrossAuthorThresholdKey, "4"),
                (AntispamSettings.CrossAuthorWindowMinutesKey, "30"),
                (AntispamSettings.DuplicateMinLengthKey, "20"))));
        Assert.Throws<InvalidOperationException>(() =>
            AntispamSettings.ReadLimits(Configuration((AntispamSettings.CrossAuthorThresholdKey, "1"))));
        Assert.Throws<InvalidOperationException>(() =>
            AntispamSettings.ReadLimits(Configuration((AntispamSettings.DuplicateWindowMinutesKey, "0"))));

    }

    [Fact]
    public void PremoderationTakesThreeFirstPostsByDefaultAndZeroTurnsItOff()
    {
        Assert.Equal(3, AntispamLimits.Default.PremoderatedPosts);
        Assert.Equal(
            5, AntispamSettings.ReadLimits(Configuration((AntispamSettings.PremoderatedPostsKey, "5"))).PremoderatedPosts);
        Assert.Equal(
            0, AntispamSettings.ReadLimits(Configuration((AntispamSettings.PremoderatedPostsKey, "0"))).PremoderatedPosts);
        Assert.Throws<InvalidOperationException>(() =>
            AntispamSettings.ReadLimits(Configuration((AntispamSettings.PremoderatedPostsKey, "-1"))));
        Assert.Throws<InvalidOperationException>(() =>
            AntispamSettings.ReadLimits(Configuration((AntispamSettings.PremoderatedPostsKey, "1001"))));
    }

    [Fact]
    public void TheListsAreAnAdminsRightAndTheQueueAModerators()
    {
        Assert.Equal(Roles.Admin, Permissions.All.Single(p => p.Name == Permissions.AntispamManage).MinimumRole);
        Assert.Equal(Roles.Moderator, Permissions.All.Single(p => p.Name == Permissions.ReviewQueue).MinimumRole);
        Assert.Equal(
            [
                SpamLists.StopWord, SpamLists.SpamDomain, SpamLists.Shortener, SpamLists.Profanity, SpamLists.Insult,
                SpamLists.ProfanityAllow,
            ],
            SpamLists.All);
    }

    [Fact]
    public void TheAverageTimeToADecisionIsInWholeSecondsAndNoneWithoutDecisions()
    {
        Assert.Null(ReviewStats.Average([]));
        Assert.Equal(90, ReviewStats.Average([TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(2)]));
        Assert.Equal(2, ReviewStats.Average([TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)]));
        Assert.Equal(0, ReviewStats.Average([TimeSpan.FromSeconds(-5)]));
    }

    [Fact]
    public void AnItemKeepsTheWholeTextAndAnExcerptOfIt()
    {
        var text = new string('б', ReviewItem.ExcerptMaxLength * 2);
        var item = ReviewItem.Pending("post", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), $"  {text} ", ["x"], held: false, DateTimeOffset.UnixEpoch);

        Assert.Equal(text, item.Text);
        Assert.Equal(ReviewItem.ExcerptMaxLength, item.Excerpt.Length);
        Assert.False(item.Held);
        // A flagged item is hidden by a newer verdict to review, and a hidden one stays hidden (#540, ADR-0181).
        item.Refresh("новый", ["y"], held: true);
        Assert.Equal(("новый", "новый", true), (item.Text, item.Excerpt, item.Held));
        item.Refresh("другой", ["z"], held: false);
        Assert.True(item.Held);
    }

    private static IConfiguration Configuration(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value)))
            .Build();
}
