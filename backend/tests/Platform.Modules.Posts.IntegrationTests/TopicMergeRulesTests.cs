namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>E15-12 (ADR-0176): what a merge of topics does to a post.</summary>
public sealed class TopicMergeRulesTests
{
    private static readonly DateTimeOffset _at = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid _author = Guid.CreateVersion7(_at.AddDays(-2));
    private static readonly Guid _from = Guid.CreateVersion7(_at.AddDays(-1));
    private static readonly Guid _into = Guid.CreateVersion7(_at.AddHours(-1));

    [Fact]
    public void APostOfTheMergedTopicMovesUnpinnedAsANewRevision()
    {
        var post = Post.CreateDraft(_author, _from, "Пост", "{}", _at);
        var revision = post.Revision;

        Assert.True(post.MoveOnTopicMerge(_from, _into, _at.AddMinutes(1)));

        Assert.Equal(_into, post.BlogId);
        Assert.Null(post.PinnedAt);
        Assert.Equal(revision + 1, post.Revision);
    }

    [Fact]
    public void ABarFromTheMergedTopicBecomesABarFromTheOther()
    {
        var personal = Guid.CreateVersion7(_at.AddDays(-3));
        var post = Post.CreateDraft(_author, _from, "Пост", "{}", _at);
        post.MoveByModeration(personal, _from, _at);

        Assert.True(post.MoveOnTopicMerge(_from, _into, _at.AddMinutes(1)));

        Assert.Equal(personal, post.BlogId);
        Assert.Equal(_into, post.BarredBlogId);
    }

    [Fact]
    public void APostElsewhereStaysAsItIs()
    {
        var post = Post.CreateDraft(_author, Guid.CreateVersion7(_at.AddDays(-4)), "Пост", "{}", _at);
        var revision = post.Revision;

        Assert.False(post.MoveOnTopicMerge(_from, _into, _at.AddMinutes(1)));
        Assert.Equal(revision, post.Revision);
    }

}
