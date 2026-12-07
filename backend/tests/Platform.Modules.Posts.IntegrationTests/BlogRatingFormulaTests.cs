using Microsoft.Extensions.Configuration;

namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>E14-04: the formula of the rating of blogs, its periods and the schedule setting (ADR-0206). No Docker.</summary>
public sealed class BlogRatingFormulaTests
{
    private static readonly Guid _a = Guid.Parse("00000000-0000-7000-8000-000000000001");
    private static readonly Guid _b = Guid.Parse("00000000-0000-7000-8000-000000000002");
    private static readonly Guid _c = Guid.Parse("00000000-0000-7000-8000-000000000003");

    [Fact]
    public void AHigherRatingIsAHigherPlaceAndThePlaceBeforeIsKept()
    {
        var places = BlogRatingFormula.Rank(
            [new(_a, 5, 1), new(_b, 20, 4), new(_c, 10, 1)],
            [new(_a, 30, 2), new(_b, 7, 1)]);

        Assert.Equal(
            [(_b, 1, 2), (_c, 2, null), (_a, 3, 1)],
            places.Select(p => (p.Score.AccountId, p.Place, p.PreviousPlace)));
    }

    [Fact]
    public void EqualRatingsAreOrderedByFewerPostsThenByTheAccount()
    {
        var places = BlogRatingFormula.Rank([new(_c, 10, 2), new(_b, 10, 2), new(_a, 10, 3)], []);

        Assert.Equal([_b, _c, _a], places.Select(p => p.Score.AccountId));
    }

    [Fact]
    public void ABlogThatGatheredNothingHasNoPlaceInEitherPeriod()
    {
        var places = BlogRatingFormula.Rank([new(_a, 0, 5), new(_b, 1, 1)], [new(_b, 0, 1)]);

        var only = Assert.Single(places);
        Assert.Equal((_b, 1, null), (only.Score.AccountId, only.Place, only.PreviousPlace));
    }

    [Fact]
    public void OnlyTheFirstPlacesAreKeptButThePlaceBeforeMayBeDeeper()
    {
        var blogs = Enumerable.Range(0, BlogRatingFormula.Size + 20).Select(_ => Guid.CreateVersion7()).ToList();
        var before = blogs.Select((id, i) => new BlogScore(id, 1000 - i, 1));
        var now = blogs.Select((id, i) => new BlogScore(id, 1000 + i, 1));

        var places = BlogRatingFormula.Rank(now, before);

        Assert.Equal(BlogRatingFormula.Size, places.Count);
        Assert.Equal((blogs[^1], 1, blogs.Count), (places[0].Score.AccountId, places[0].Place, places[0].PreviousPlace));
    }

    [Fact]
    public void ThePeriodsAreAMonthAndAWeek()
    {
        Assert.Equal(TimeSpan.FromDays(30), BlogRatingPeriods.Length("month"));
        Assert.Equal(TimeSpan.FromDays(7), BlogRatingPeriods.Length("week"));
        Assert.False(BlogRatingPeriods.IsPeriod("day"));
        Assert.Throws<ArgumentOutOfRangeException>(() => BlogRatingPeriods.Length("all"));
    }

    [Theory]
    [InlineData(null, 600)]
    [InlineData("0", 0)]
    [InlineData("86400", 86400)]
    public void TheIntervalIsReadFromTheSettings(string? value, int seconds) =>
        Assert.Equal(TimeSpan.FromSeconds(seconds), PostsSettings.ReadBlogRatingInterval(Configuration(value)));

    [Theory]
    [InlineData("-1")]
    [InlineData("86401")]
    [InlineData("often")]
    public void AnInvalidIntervalIsRefused(string value) =>
        Assert.Throws<InvalidOperationException>(() => PostsSettings.ReadBlogRatingInterval(Configuration(value)));

    private static IConfiguration Configuration(string? value) => new ConfigurationBuilder()
        .AddInMemoryCollection([new(PostsSettings.BlogRatingIntervalSecondsKey, value)])
        .Build();
}
