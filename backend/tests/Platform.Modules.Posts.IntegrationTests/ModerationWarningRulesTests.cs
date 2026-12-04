namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>
/// E15-06 (FR-MOD, ADR-0198): how the moderation warning sits on a post — replaced by a new text, kept while the post is
/// taken off, gone with the post's erasure. Who may put it and the text's limits are checked by the API
/// (WarningApiTests).
/// </summary>
public sealed class ModerationWarningRulesTests
{
    private static readonly DateTimeOffset _now = new(2026, 1, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid _author = Guid.CreateVersion7(_now);
    private static readonly Guid _blog = Guid.CreateVersion7(_now.AddSeconds(1));
    private static readonly string _body = PostFactory.Body("Текст.");

    [Fact]
    public void ANewTextReplacesTheWarningAndTheSameTextKeepsItsTime()
    {
        var post = Published();
        post.Warn("Первое.", _now);
        post.Warn("Первое.", _now.AddMinutes(1));
        Assert.Equal(_now, post.ModerationWarnedAt);

        post.Warn("Второе.", _now.AddMinutes(2));
        Assert.Equal("Второе.", post.ModerationWarning);
        Assert.Equal(_now.AddMinutes(2), post.ModerationWarnedAt);

        post.Warn(null, _now);
        Assert.Null(post.ModerationWarning);
        Assert.Null(post.ModerationWarnedAt);
    }

    [Fact]
    public void TheWarningStaysWhileThePostIsTakenOffAndGoesWithItsErasure()
    {
        var post = Published();
        post.Warn("Пояснение.", _now);
        post.Unpublish(_now);
        Assert.Equal("Пояснение.", post.ModerationWarning);

        post.Purge(_now);
        Assert.Null(post.ModerationWarning);
        Assert.Null(post.ModerationWarnedAt);
    }

    [Fact]
    public void ADeletedPostIsNotWarned()
    {
        var post = Published();
        post.Delete(_now);
        Assert.Throws<InvalidOperationException>(() => post.Warn("Пояснение.", _now));
    }

    private static Post Published()
    {
        var post = Post.CreateDraft(_author, _blog, "Пост", _body, _now);
        post.Publish(_now);
        return post;
    }
}
