namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>E07-12 (ADR-0211): how close two posts are and which of the close ones «Читайте также» shows.</summary>
public sealed class RecommendationRulesTests
{
    private static readonly Guid _author = Guid.CreateVersion7();
    private static readonly Guid _topic = Guid.CreateVersion7();
    private static readonly DateTimeOffset _now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
    private static readonly RecommendationSubject _subject = new(_author, _topic, ["наука", "космос", "луна", "марс"]);

    [Fact]
    public void PointsAreOfTheTopicTheCommonTagsAndTheAuthor()
    {
        Assert.Equal(0, RecommendationRules.Points(_subject, Candidate(tags: ["кино"])));
        Assert.Equal(1, RecommendationRules.Points(_subject, Candidate(author: _author)));
        Assert.Equal(2, RecommendationRules.Points(_subject, Candidate(tags: ["наука", "кино"])));
        Assert.Equal(3, RecommendationRules.Points(_subject, Candidate(blog: _topic)));
        Assert.Equal(8, RecommendationRules.Points(_subject, Candidate(_author, _topic, ["наука", "космос"])));
    }

    [Fact]
    public void AtMostThreeCommonTagsCount() =>
        Assert.Equal(6, RecommendationRules.Points(_subject, Candidate(tags: ["наука", "космос", "луна", "марс"])));

    [Fact]
    public void APostInAPersonalBlogHasNoTopicToShare()
    {
        var subject = _subject with { TopicId = null };

        Assert.Equal(0, RecommendationRules.Points(subject, Candidate(blog: _topic)));
    }

    [Fact]
    public void TheClosestAreFirstThenTheHottestThenTheNewest()
    {
        var byAuthor = Candidate(author: _author, hotness: 100);
        var cold = Candidate(blog: _topic, hotness: 1);
        var hot = Candidate(blog: _topic, hotness: 2);
        var older = Candidate(blog: _topic, hotness: null);
        var newer = Candidate(blog: _topic, hotness: null) with { PublishedAt = _now.AddMinutes(1) };
        var tagged = Candidate(tags: ["наука", "космос"], hotness: 0);

        Assert.Equal(
            [tagged.Id, hot.Id, cold.Id, newer.Id, older.Id, byAuthor.Id],
            RecommendationRules.Choose(_subject, [byAuthor, older, cold, newer, hot, tagged, hot]));
    }

    [Fact]
    public void AtMostSixPostsAndThreeOfOneAuthorAreChosenAndNoneWithoutAPoint()
    {
        var own = Enumerable.Range(0, 5).Select(i => Candidate(_author, _topic, hotness: i)).ToList();
        var others = Enumerable.Range(0, 5).Select(i => Candidate(blog: _topic, hotness: i)).ToList();

        Assert.Equal(
            [own[4].Id, own[3].Id, own[2].Id, others[4].Id, others[3].Id, others[2].Id],
            RecommendationRules.Choose(_subject, [.. own, .. others]));
        Assert.Equal(3, RecommendationRules.Choose(_subject, own).Count);
        Assert.Empty(RecommendationRules.Choose(_subject, [Candidate(hotness: 1000)]));
    }

    private static RecommendationCandidate Candidate(
        Guid? author = null, Guid? blog = null, string[]? tags = null, double? hotness = 0) =>
        new(Guid.CreateVersion7(), blog ?? Guid.CreateVersion7(), author ?? Guid.CreateVersion7(), tags ?? [], _now, hotness);
}
