using Platform.Testing.Time;

namespace Platform.Modules.Comments.IntegrationTests;

/// <summary>
/// E09-12: the comment the post's author pins (ADR-0167) — which comment may be pinned, what deleting it does, and its
/// thread first in either order. No database.
/// </summary>
public sealed class CommentPinTests
{
    private static readonly DateTimeOffset _now = TestClock.Create().GetUtcNow();
    private static readonly Guid _post = Guid.CreateVersion7(_now);
    private static readonly Guid _author = Guid.CreateVersion7(_now.AddSeconds(1));

    [Fact]
    public void OnlyACommentUnderThePostThatIsNotDeletedMayBePinned()
    {
        var root = Comment.CreateNative(_author, _post, parent: null, "Корень", _now);
        var reply = Comment.CreateNative(_author, _post, root, "Ответ", _now.AddMinutes(1));
        var deleted = Comment.CreateNative(_author, _post, parent: null, "Удалён", _now);
        deleted.Delete(_now.AddMinutes(2));

        Assert.Equal(CommentPin.Allowed, CommentRules.PinProblem(root));
        Assert.Equal(CommentPin.NotTopLevel, CommentRules.PinProblem(reply));
        Assert.Equal(CommentPin.Deleted, CommentRules.PinProblem(deleted));
        Assert.Throws<InvalidOperationException>(() => reply.Pin(_now));
        Assert.Throws<InvalidOperationException>(() => deleted.Pin(_now));
    }

    [Fact]
    public void PinKeepsItsFirstTimeAndDeletingTakesItOff()
    {
        var comment = Comment.CreateNative(_author, _post, parent: null, "Корень", _now);

        comment.Pin(_now.AddMinutes(1));
        comment.Pin(_now.AddMinutes(2));
        Assert.Equal(_now.AddMinutes(1), comment.PinnedAt);

        comment.Delete(_now.AddMinutes(3));
        Assert.Null(comment.PinnedAt);
    }

    [Theory]
    [InlineData(CommentSort.Popular)]
    [InlineData(CommentSort.Date)]
    public void PinnedThreadComesFirstInEitherOrderAndOnlyThere(CommentSort sort)
    {
        var first = Comment.CreateNative(_author, _post, parent: null, "1", _now);
        var second = Comment.CreateNative(_author, _post, parent: null, "2", _now.AddMinutes(1));
        var reply = Comment.CreateNative(_author, _post, second, "2.1", _now.AddMinutes(2));
        var third = Comment.CreateNative(_author, _post, parent: null, "3", _now.AddMinutes(3));
        second.Pin(_now.AddMinutes(4));
        var tree = new[] { first, second, reply, third }.OrderBy(c => c.Path, StringComparer.Ordinal).ToArray();

        var sorted = CommentTree.Sorted(CommentTree.Shown(tree, 0, levels: null), sort);

        Assert.Equal([second.Id, reply.Id], sorted.Take(2).Select(s => s.Comment.Id));
        Assert.Equal(4, sorted.Count);
        Assert.Single(sorted, s => s.Comment.Id == second.Id);
    }

    [Fact]
    public void LaterPinWinsWhenTwoAreMarked()
    {
        var first = Comment.CreateNative(_author, _post, parent: null, "1", _now);
        var second = Comment.CreateNative(_author, _post, parent: null, "2", _now.AddMinutes(1));
        first.Pin(_now.AddMinutes(3));
        second.Pin(_now.AddMinutes(2));

        var sorted = CommentTree.Sorted(CommentTree.Shown([first, second], 0, levels: null), CommentSort.Date);

        Assert.Equal([first.Id, second.Id], sorted.Select(s => s.Comment.Id));
    }
}
