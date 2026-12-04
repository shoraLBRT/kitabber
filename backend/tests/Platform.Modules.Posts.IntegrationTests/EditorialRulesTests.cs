namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>
/// E07-14 (FR-POST, ADR-0194): which post is marked a material of the platform and pinned on the main feeds, and what
/// takes the pin off. Who may do it is the editorial staff's right, checked by the API (EditorialApiTests).
/// </summary>
public sealed class EditorialRulesTests
{
    private static readonly DateTimeOffset _now = new(2026, 1, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid _author = Guid.CreateVersion7(_now);
    private static readonly Guid _blog = Guid.CreateVersion7(_now.AddSeconds(1));
    private static readonly string _body = PostFactory.Body("Текст.");

    [Fact]
    public void AMarkKeepsItsFirstTimeAndStaysWhileThePostIsTakenOff()
    {
        var post = Published();
        post.MarkEditorial(true, _now);
        post.MarkEditorial(true, _now.AddMinutes(1));
        Assert.Equal(_now, post.EditorialAt);

        post.Unpublish(_now);
        Assert.Equal(_now, post.EditorialAt);
        post.MarkEditorial(false, _now);
        Assert.Null(post.EditorialAt);
    }

    [Fact]
    public void OnlyAPublishedPostThatIsNotARepostIsPinnedOnTheMainFeeds()
    {
        var draft = Post.CreateDraft(_author, _blog, "Черновик", _body, _now);
        Assert.Throws<InvalidOperationException>(() => draft.PinOnHome(_now));

        var post = Published();
        post.PinOnHome(_now);
        post.PinOnHome(_now.AddMinutes(1));
        Assert.Equal(_now, post.HomePinnedAt);
        post.UnpinFromHome();
        Assert.Null(post.HomePinnedAt);
    }

    [Fact]
    public void TakingThePostOffDeletingOrPurgingItTakesThePinOff()
    {
        var unpublished = Pinned();
        unpublished.Unpublish(_now);
        Assert.Null(unpublished.HomePinnedAt);

        var deleted = Pinned();
        deleted.Delete(_now);
        Assert.Null(deleted.HomePinnedAt);
        Assert.Throws<InvalidOperationException>(() => deleted.MarkEditorial(true, _now));

        var purged = Pinned();
        purged.MarkEditorial(true, _now);
        purged.Purge(_now);
        Assert.Null(purged.HomePinnedAt);
        Assert.Null(purged.EditorialAt);
    }

    private static Post Pinned()
    {
        var post = Published();
        post.PinOnHome(_now);
        return post;
    }

    private static Post Published()
    {
        var post = Post.CreateDraft(_author, _blog, "Пост", _body, _now);
        post.Publish(_now);
        return post;
    }
}
