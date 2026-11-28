using Platform.Modules.Blogs.Contracts;

namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>E04-07 (FR-PROFILE, ADR-0126): who may pin which post at the top of a blog, and what drops the pin.</summary>
public sealed class PinRulesTests
{
    private static readonly DateTimeOffset _now = new(2026, 1, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid _author = Guid.CreateVersion7(_now);
    private static readonly Guid _stranger = Guid.CreateVersion7(_now.AddSeconds(1));
    private static readonly BlogSummary _blog = new(Guid.CreateVersion7(_now.AddSeconds(2)), BlogKind.Personal, _author);
    private static readonly BlogSummary _topic = new(Guid.CreateVersion7(_now.AddSeconds(3)), BlogKind.Topic, _stranger);
    private static readonly string _body = PostFactory.Body("Текст.");

    [Fact]
    public void AuthorPinsTheirPublishedPostInTheirOwnBlog()
    {
        var post = Published(_blog);

        Assert.Null(PostRules.PinRefusalOf(post, _author, _blog));
        post.Pin(_now);
        post.Pin(_now.AddMinutes(1));
        Assert.Equal(_now, post.PinnedAt);
        post.Unpin();
        Assert.Null(post.PinnedAt);
    }

    [Fact]
    public void OnlyTheAuthorsPublishedPostInTheirPersonalBlogIsPinned()
    {
        var draft = Post.CreateDraft(_author, _blog.Id, "Черновик", _body, _now);
        var deleted = Published(_blog);
        deleted.Delete(_now);

        Assert.Equal(PinRefusal.NotAuthor, PostRules.PinRefusalOf(Published(_blog), _stranger, _blog));
        Assert.Equal(PinRefusal.NotPublished, PostRules.PinRefusalOf(draft, _author, _blog));
        Assert.Equal(PinRefusal.NotFound, PostRules.PinRefusalOf(draft, _stranger, _blog));
        Assert.Equal(PinRefusal.NotFound, PostRules.PinRefusalOf(deleted, _author, _blog));
        Assert.Equal(PinRefusal.NotOwnBlog, PostRules.PinRefusalOf(Published(_topic), _author, _topic));
        Assert.Equal(PinRefusal.NotOwnBlog, PostRules.PinRefusalOf(Published(_blog), _author, blog: null));
        Assert.Throws<InvalidOperationException>(() => draft.Pin(_now));
    }

    [Fact]
    public void MovingOrDeletingThePostDropsItsPin()
    {
        var moved = Published(_blog);
        moved.Pin(_now);
        moved.Edit(_blog.Id, "Тот же блог", _body, _now);
        Assert.NotNull(moved.PinnedAt);
        moved.Edit(_topic.Id, "В теме", _body, _now);
        Assert.Null(moved.PinnedAt);

        var deleted = Published(_blog);
        deleted.Pin(_now);
        deleted.Delete(_now);
        Assert.Null(deleted.PinnedAt);
    }

    private static Post Published(BlogSummary blog)
    {
        var post = Post.CreateDraft(_author, blog.Id, "Пост", _body, _now);
        post.Publish(_now);
        return post;
    }
}
