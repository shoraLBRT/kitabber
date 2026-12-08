namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>E14-07 (ADR-0233): whom the widget «Интересные блоги» offers one reader, with no database.</summary>
public sealed class InterestingBlogsTests
{
    private static readonly List<InterestingBlogCandidate> _candidates =
        [.. Enumerable.Range(1, 12).Select(n => new InterestingBlogCandidate(
            Guid.CreateVersion7(), new InterestingBlogView(Guid.CreateVersion7(), "personal", $"Блог {n}", null, [], 100 - n)))];

    private static readonly HashSet<Guid> _none = [];

    [Fact]
    public void TheFirstOfTheRatingAreOfferedInItsOrder() =>
        Assert.Equal(["Блог 1", "Блог 2", "Блог 3"], Names(_none, _none, 3));

    [Fact]
    public void TheNextPlacesFillInForTheBlogsLeftOut()
    {
        var blogs = _candidates.Take(8).Select(c => c.Blog.Id).ToHashSet();
        var owners = new HashSet<Guid> { _candidates[9].OwnerAccountId };

        Assert.Equal(["Блог 9", "Блог 11"], Names(blogs, owners, 2));
    }

    [Fact]
    public void NothingIsOfferedWhenEveryBlogIsLeftOut() =>
        Assert.Empty(Names([.. _candidates.Select(c => c.Blog.Id)], _none, InterestingBlogs.DefaultLimit));

    private static IEnumerable<string?> Names(HashSet<Guid> blogs, HashSet<Guid> owners, int limit) =>
        InterestingBlogs.ForReader(_candidates, blogs, owners, limit).Select(b => b.Name);
}
