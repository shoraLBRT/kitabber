namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>
/// E07-08 (FR-POST, ADR-0155): taking a published post off makes it the author's draft again, with its address and the
/// date of its first publication kept; it is gone for everyone else until it is published again.
/// </summary>
public sealed class UnpublishRulesTests
{
    private static readonly DateTimeOffset _now = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid _author = Guid.CreateVersion7(_now);
    private static readonly Guid _stranger = Guid.CreateVersion7(_now.AddSeconds(1));
    private static readonly Guid _blog = Guid.CreateVersion7(_now.AddSeconds(2));
    private static readonly string _body = PostFactory.Body("Текст про #котов.");

    [Fact]
    public void UnpublishedPostIsADraftWithItsFirstPublicationKept()
    {
        var post = Published();
        post.Pin(_now);
        var revision = post.Revision;

        post.Unpublish(_now.AddHours(1));

        Assert.Equal(PostStatus.Draft, post.Status);
        Assert.True(post.IsUnpublished);
        Assert.Equal(_now, post.PublishedAt);
        Assert.Equal(_now.AddHours(1), post.UpdatedAt);
        Assert.Equal(revision + 1, post.Revision);
        Assert.Empty(post.Tags);
        Assert.Null(post.PinnedAt);
    }

    [Fact]
    public void PublishingAgainKeepsTheAddressAndTheFirstDate()
    {
        var post = Published();
        var slug = PostSlug.From(post.Title);
        post.Unpublish(_now.AddHours(1));

        post.Publish(_now.AddHours(2));

        Assert.Equal(PostStatus.Published, post.Status);
        Assert.False(post.IsUnpublished);
        Assert.Equal(_now, post.PublishedAt);
        Assert.Equal(slug, PostSlug.From(post.Title));
        Assert.Equal(["котов"], post.Tags);
    }

    [Fact]
    public void UnpublishingADraftChangesNothingAndARepostIsRefused()
    {
        var draft = Post.CreateDraft(_author, _blog, "Черновик", _body, _now);
        var revision = draft.Revision;
        draft.Unpublish(_now.AddHours(1));
        Assert.Equal((PostStatus.Draft, (DateTimeOffset?)null, revision), (draft.Status, draft.PublishedAt, draft.Revision));
        Assert.False(draft.IsUnpublished);

        var repost = Post.CreateRepost(_author, _blog, Guid.CreateVersion7(_now), "Смотрите", _now);
        Assert.Throws<InvalidOperationException>(() => repost.Unpublish(_now));
    }

    [Fact]
    public void UnpublishedPostIsGoneForEveryoneButTheAuthor()
    {
        var post = Published();
        Assert.False(PostRules.IsGoneFor(post, null));

        post.Unpublish(_now.AddHours(1));

        Assert.True(PostRules.IsGoneFor(post, null));
        Assert.True(PostRules.IsGoneFor(post, _stranger));
        Assert.False(PostRules.IsGoneFor(post, _author));
        Assert.True(PostRules.MaySee(post, _author));
        Assert.False(PostRules.MaySee(post, _stranger));
    }

    [Fact]
    public void ANeverPublishedOrDeletedPostIsNotGoneButMissing()
    {
        var draft = Post.CreateDraft(_author, _blog, "Черновик", _body, _now);
        var deleted = Published();
        deleted.Unpublish(_now.AddHours(1));
        deleted.Delete(_now.AddHours(2));

        Assert.False(PostRules.IsGoneFor(draft, _stranger));
        Assert.False(PostRules.IsGoneFor(deleted, _stranger));
    }

    private static Post Published()
    {
        var post = Post.CreateDraft(_author, _blog, "Про котов", _body, _now);
        post.Publish(_now);
        return post;
    }
}
