using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Pages;

namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>
/// E14-06 (ADR-0221): what is taken for a reader's interests and which posts are recommended to them, on reference data.
/// </summary>
public sealed class RecommendedPostRulesTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid _science = Guid.CreateVersion7();
    private static readonly Guid _cinema = Guid.CreateVersion7();
    private static readonly Guid _anna = Guid.CreateVersion7();
    private static readonly Guid _boris = Guid.CreateVersion7();

    /// <summary>The reference reader: follows «Наука» and Анна, lately read «Кино», Борис and four tags.</summary>
    private static readonly ReaderInterests _reader = new(
        Set(_science), Set(_anna), Set(_cinema), Set(_boris), Set("космос", "луна", "марс", "сатурн"));

    private static readonly ReaderInterests _nobody = RecommendedPostRules.Interests([], []);

    [Fact]
    public void TheInterestsAreTheSubscriptionsAndWhatRepeatsInTheOpenedPosts()
    {
        var once = Guid.CreateVersion7();

        var interests = RecommendedPostRules.Interests(
            [
                new BlogSummary(_science, BlogKind.Topic, Guid.CreateVersion7()),
                new BlogSummary(Guid.CreateVersion7(), BlogKind.Personal, _anna),
            ],
            [
                new RecommendationSubject(_boris, _cinema, ["космос", "кино"]),
                new RecommendationSubject(_boris, null, ["космос"]),
                new RecommendationSubject(once, _cinema, ["луна", "луна"]),
            ]);

        Assert.Equal([_science], interests.FollowedTopics);
        Assert.Equal([_anna], interests.FollowedAuthors);
        Assert.Equal([_cinema], interests.ReadTopics);
        Assert.Equal([_boris], interests.ReadAuthors);
        Assert.Equal(["космос"], interests.ReadTags);
    }

    [Fact]
    public void ThePointsAreOfTheSubscriptionsAndOfWhatWasRead()
    {
        Assert.Equal(0, Points(Candidate(tags: ["театр"])));
        Assert.Equal(3, Points(Candidate(blog: _science)));
        Assert.Equal(3, Points(Candidate(author: _anna)));
        Assert.Equal(2, Points(Candidate(blog: _cinema)));
        Assert.Equal(2, Points(Candidate(author: _boris)));
        Assert.Equal(1, Points(Candidate(tags: ["луна", "театр"])));
        Assert.Equal(3, Points(Candidate(tags: ["космос", "луна", "марс", "сатурн"])));
        Assert.Equal(7, Points(Candidate(_boris, _science, ["космос", "луна"])));
    }

    [Fact]
    public void APostOlderThanThirtyDaysHasNoPoints()
    {
        Assert.Equal(3, Points(Candidate(blog: _science) with { PublishedAt = _now.AddDays(-30) }));
        Assert.Equal(0, Points(Candidate(blog: _science) with { PublishedAt = _now.AddDays(-30).AddSeconds(-1) }));
    }

    [Fact]
    public void TheBestMatchIsFirstAndThePopularPostsFollow()
    {
        var popular = Candidate(hotness: 100);
        var lessPopular = Candidate(hotness: 50);
        var oldFollowed = Candidate(_anna, _science, hotness: 60) with { PublishedAt = _now.AddDays(-31) };
        var tagged = Candidate(tags: ["луна"], hotness: 1);
        var cold = Candidate(blog: _science, hotness: 1);
        var hot = Candidate(blog: _science, hotness: 2);
        var both = Candidate(_anna, _science, hotness: 0);

        var (posts, personal) = RecommendedPostRules.Choose(
            _reader, [popular, lessPopular, oldFollowed, tagged, cold, hot, both, hot], _now);

        Assert.Equal(
            [both.Id, hot.Id, cold.Id, tagged.Id, popular.Id, oldFollowed.Id, lessPopular.Id], posts);
        Assert.True(personal);
    }

    [Fact]
    public void AReaderNothingIsKnownAboutGetsThePopularPosts()
    {
        var cold = Candidate(_anna, _science, ["луна"], hotness: 1);
        var hot = Candidate(hotness: 2);

        var (posts, personal) = RecommendedPostRules.Choose(_nobody, [cold, hot], _now);

        Assert.Equal([hot.Id, cold.Id], posts);
        Assert.False(personal);
    }

    [Fact]
    public void AtMostThreePostsOfAnAuthorFiveOfATopicAndTwentyInAllAreChosen()
    {
        var ofAnna = Enumerable.Range(0, 5).Select(i => Candidate(_anna, hotness: 100 - i)).ToList();
        var ofScience = Enumerable.Range(0, 8).Select(i => Candidate(blog: _science, hotness: 50 - i)).ToList();
        var popular = Enumerable.Range(0, 30).Select(i => Candidate(hotness: 30 - i)).ToList();

        var (posts, _) = RecommendedPostRules.Choose(_reader, [.. popular, .. ofScience, .. ofAnna], _now);

        Assert.Equal(
            [.. ofAnna.Take(3).Concat(ofScience.Take(5)).Concat(popular.Take(12)).Select(c => c.Id)], posts);
    }

    private static int Points(RecommendationCandidate candidate) => RecommendedPostRules.Points(_reader, candidate, _now);

    private static HashSet<T> Set<T>(params T[] values) => [.. values];

    private static RecommendationCandidate Candidate(
        Guid? author = null, Guid? blog = null, string[]? tags = null, double? hotness = 0) =>
        new(Guid.CreateVersion7(), blog ?? Guid.CreateVersion7(), author ?? Guid.CreateVersion7(), tags ?? [], _now, hotness);
}

/// <summary>
/// E14-06 (ADR-0221): the page «Правила рекомендаций» is the publication of the rules, so its numbers are those of the
/// code. A failure here means the text in StaticPageCatalog has to change together with the rules — and the owner has to
/// be told, because a text saved in the admin panel does not change by itself.
/// </summary>
public sealed class PublishedRecommendationRulesTests
{
    private static readonly string[] _sections =
        StaticPageCatalog.Find(StaticPageCatalog.Recommendations)!.Text.Split("## ");

    [Fact]
    public void TheTextOfTheRecommendedPostsHasTheNumbersOfTheCode()
    {
        AssertSays(
            "Рекомендованные посты",
            $"за последние {RecommendedPostRules.FreshDays} дней",
            $"- {RecommendedPostRules.FollowedPoints} балла — вы подписаны на тему",
            $"- {RecommendedPostRules.FollowedPoints} балла — вы подписаны на автора",
            $"- {RecommendedPostRules.ReadPoints} балла — вы недавно читали эту тему",
            $"- {RecommendedPostRules.ReadPoints} балла — вы недавно читали этого автора",
            $"- {RecommendedPostRules.TagPoints} балл за каждый хэштег",
            $"не больше {RecommendedPostRules.CountedTags * RecommendedPostRules.TagPoints} баллов",
            $"в {RecommendedPostRules.Repeats} из последних {RecommendedPostRules.OpenedPosts} открытых",
            $"не больше {RecommendedPostRules.Max} постов",
            $"не больше {RecommendedPostRules.MaxOfOneAuthor} одного автора",
            $"не больше {RecommendedPostRules.MaxOfOneTopic} из одной темы",
            $"{PostRecommendationEndpoints.PoolSize} самых популярных и по {PostRecommendationEndpoints.PoolSize} самых новых");
        AssertSays("Что учитывается", $"История хранится {ViewedHistory.Lifetime.TotalDays} дней");
    }

    [Fact]
    public void TheTextOfReadAlsoHasTheNumbersOfTheCode() =>
        AssertSays(
            "Читайте также",
            $"- {RecommendationRules.TopicPoints} балла — та же тема",
            $"- {RecommendationRules.TagPoints} балла за каждый общий хэштег, считаются не больше {RecommendationRules.CountedTags}",
            $"- {RecommendationRules.AuthorPoints} балл — тот же автор",
            $"не больше {RecommendationRules.Max} постов",
            $"не больше {RecommendationRules.MaxOfOneAuthor} одного автора",
            $"по {PostRecommendationEndpoints.PoolSize} самых новых",
            $"меньше {RecommendationRules.Min}, блок дополняют");

    [Fact]
    public void TheTextOfTheInterestingBlogsHasTheNumbersOfTheCode() =>
        AssertSays(
            "Интересные блоги",
            $"первые {InterestingBlogs.DefaultLimit} блогов",
            $"за последние {BlogRatingPeriods.Length(BlogRatingPeriods.Month).TotalDays} дней");

    private static void AssertSays(string heading, params string[] phrases)
    {
        var section = Assert.Single(_sections, s => s.StartsWith(heading + "\n", StringComparison.Ordinal));
        Assert.All(phrases, phrase => Assert.Contains(phrase, section, StringComparison.Ordinal));
    }
}
