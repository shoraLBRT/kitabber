using Platform.Modules.Posts.Contracts;

namespace Platform.Modules.Comments.IntegrationTests;

/// <summary>E05-24 (ADR-0150): the rule of who may write under a post, by its author's choice.</summary>
public sealed class CommentPermissionsTests
{
    private static readonly Guid _author = Guid.CreateVersion7();
    private static readonly Guid _reader = Guid.CreateVersion7();

    private static PostSummary Post(PostCommentPolicy policy) => new(Guid.CreateVersion7(), Guid.CreateVersion7(), _author, policy);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnOpenPostTakesEveryone(bool subscribed)
    {
        Assert.Null(CommentPermissions.ClosedFor(Post(PostCommentPolicy.Everyone), _reader, subscribed));
        Assert.Null(CommentPermissions.ClosedFor(Post(PostCommentPolicy.Everyone), accountId: null, subscribed));
    }

    [Fact]
    public void APostForSubscribersTakesOnlyThemAndTheAuthor()
    {
        var post = Post(PostCommentPolicy.Subscribers);

        Assert.Equal(CommentPermissions.Subscribers, CommentPermissions.ClosedFor(post, _reader, subscribed: false));
        Assert.Equal(CommentPermissions.Subscribers, CommentPermissions.ClosedFor(post, accountId: null, subscribed: false));
        Assert.Null(CommentPermissions.ClosedFor(post, _reader, subscribed: true));
        Assert.Null(CommentPermissions.ClosedFor(post, _author, subscribed: false));
    }

    [Fact]
    public void AClosedPostTakesOnlyItsAuthor()
    {
        var post = Post(PostCommentPolicy.Nobody);

        Assert.Equal(CommentPermissions.Nobody, CommentPermissions.ClosedFor(post, _reader, subscribed: true));
        Assert.Equal(CommentPermissions.Nobody, CommentPermissions.ClosedFor(post, accountId: null, subscribed: false));
        Assert.Null(CommentPermissions.ClosedFor(post, _author, subscribed: false));
    }
}
