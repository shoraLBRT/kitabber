using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Posts.Contracts;

namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>E05-24 (ADR-0150): the settings of publishing — the cover and who may comment — without a container.</summary>
public sealed class PostSettingsRulesTests
{
    private static readonly DateTimeOffset _now = new(2026, 1, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid _author = Guid.CreateVersion7(_now);
    private static readonly Guid _blog = Guid.CreateVersion7(_now.AddSeconds(1));

    [Fact]
    public void ANewPostTakesTheBlogsDefaultAsItsOwnPolicy()
    {
        Assert.Equal(PostCommentPolicy.Everyone, PostRules.CommentPolicyOf(BlogCommentPolicy.Everyone));
        Assert.Equal(PostCommentPolicy.Subscribers, PostRules.CommentPolicyOf(BlogCommentPolicy.Subscribers));
        Assert.Equal(PostCommentPolicy.Nobody, PostRules.CommentPolicyOf(BlogCommentPolicy.Nobody));
    }

    [Fact]
    public void NewPostHasNoCoverAndTakesEveryonesComments()
    {
        var post = Post.CreateDraft(_author, _blog, "Пост", PostFactory.Body("Текст."), _now);

        Assert.Null(post.CoverMediaId);
        Assert.Equal(PostCommentPolicy.Everyone, post.CommentPolicy);
    }

    [Fact]
    public void ConfigureSetsTheCoverAndThePolicyAndAnEmptyCoverIsNone()
    {
        var post = Post.CreateDraft(_author, _blog, "Пост", PostFactory.Body("Текст."), _now);
        var cover = Guid.CreateVersion7(_now);

        post.Configure(cover, PostCommentPolicy.Subscribers);
        Assert.Equal(cover, post.CoverMediaId);
        Assert.Equal(PostCommentPolicy.Subscribers, post.CommentPolicy);

        post.Configure(Guid.Empty, PostCommentPolicy.Nobody);
        Assert.Null(post.CoverMediaId);
        Assert.Equal(PostCommentPolicy.Nobody, post.CommentPolicy);
    }

    [Fact]
    public void ARepostAndAnUnknownPolicyAreNotConfigured()
    {
        var repost = Post.CreateRepost(_author, _blog, Guid.CreateVersion7(_now), text: null, _now);
        var post = Post.CreateDraft(_author, _blog, "Пост", PostFactory.Body("Текст."), _now);

        Assert.Throws<InvalidOperationException>(() => repost.Configure(null, PostCommentPolicy.Nobody));
        Assert.Throws<ArgumentOutOfRangeException>(() => post.Configure(null, (PostCommentPolicy)42));
    }

    [Theory]
    [InlineData("everyone", PostCommentPolicy.Everyone)]
    [InlineData(" Subscribers ", PostCommentPolicy.Subscribers)]
    [InlineData("NOBODY", PostCommentPolicy.Nobody)]
    [InlineData("friends", null)]
    [InlineData("", null)]
    public void PolicyIsReadByItsName(string name, PostCommentPolicy? expected) =>
        Assert.Equal(expected, PostRules.CommentPolicyOf(name));

    [Fact]
    public void CoverIsCutToTheProportionsOfALinkPreview()
    {
        Assert.All(PostImages.CoverVariants, v => Assert.Equal(1200.0 / 630, (double)v.Width / v.Height!.Value, 3));
        Assert.Equal((1200, 630), (PostImages.OpenGraphVariant.Width, PostImages.OpenGraphVariant.Height!.Value));
    }
}
