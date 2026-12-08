using Platform.Testing.Time;

namespace Platform.Modules.Comments.IntegrationTests;

/// <summary>
/// E09-13 (ADR-0184): the post's author deletes a comment with every reply under it; the stubs above it left with no
/// replies go too, the rest of the thread stays. No database.
/// </summary>
public sealed class CommentThreadDeleteTests
{
    private static readonly DateTimeOffset _now = TestClock.Create().GetUtcNow();
    private static readonly Guid _post = Guid.CreateVersion7(_now);
    private static readonly Guid _author = Guid.CreateVersion7(_now.AddSeconds(1));
    private static readonly Guid _other = Guid.CreateVersion7(_now.AddSeconds(2));

    [Fact]
    public void ThreadGoesWithEveryReplyAndTheRestStays()
    {
        var root = Comment.CreateNative(_author, _post, parent: null, "Корень", _now);
        var middle = Comment.CreateNative(_other, _post, root, "Середина", _now.AddMinutes(1));
        var leaf = Comment.CreateNative(_author, _post, middle, "Лист", _now.AddMinutes(2));
        var deeper = Comment.CreateNative(_other, _post, leaf, "Глубже", _now.AddMinutes(3));
        var sibling = Comment.CreateNative(_other, _post, root, "Сосед", _now.AddMinutes(4));

        var removed = CommentTree.DeleteThread([root, middle, leaf, deeper, sibling], middle.Id);

        Assert.Equal([middle, leaf, deeper], removed);
        Assert.False(root.IsDeleted);
        Assert.False(sibling.IsDeleted);
    }

    [Fact]
    public void StubsLeftWithNoRepliesGoTooAndAStubWithOthersStays()
    {
        var root = Comment.CreateNative(_author, _post, parent: null, "Корень", _now);
        var middle = Comment.CreateNative(_other, _post, root, "Середина", _now.AddMinutes(1));
        var leaf = Comment.CreateNative(_other, _post, middle, "Лист", _now.AddMinutes(2));
        var sibling = Comment.CreateNative(_other, _post, root, "Сосед", _now.AddMinutes(3));
        root.Delete(_now);
        middle.Delete(_now);

        // The middle stub held only the leaf; the root stub still holds the sibling.
        Assert.Equal([leaf, middle], CommentTree.DeleteThread([root, middle, leaf, sibling], leaf.Id));
        // A stub's own thread goes whole, and with it the stub above that holds nothing else.
        Assert.Equal([middle, leaf, root], CommentTree.DeleteThread([root, middle, leaf], middle.Id));
        Assert.Equal([root, middle, leaf, sibling], CommentTree.DeleteThread([root, middle, leaf, sibling], root.Id));
    }

    [Fact]
    public void AStubStandsOnlyOverAShownReplyAndKeepsTheOneAModeratorMayGiveBack()
    {
        var root = Comment.CreateNative(_author, _post, parent: null, "Корень", _now);
        var middle = Comment.CreateNative(_other, _post, root, "Середина", _now.AddMinutes(1));
        var leaf = Comment.CreateNative(_other, _post, middle, "Лист", _now.AddMinutes(2));
        var next = Comment.CreateNative(_other, _post, parent: null, "Рядом", _now.AddMinutes(3));
        middle.TakeDown(_now);
        Assert.Equal([root, middle, leaf, next], CommentTree.WithoutEmptyStubs([root, middle, leaf, next]));

        // Its author deletes the leaf: the stub a moderator made is not seen, but it is not removed (ADR-0225).
        Assert.Equal([leaf], CommentTree.Delete([root, middle, leaf], leaf.Id, _now));
        Assert.Equal([root, next], CommentTree.WithoutEmptyStubs([root, middle, next]));
        Assert.Empty(CommentTree.Delete([root, middle], root.Id, _now));
        Assert.Equal([next], CommentTree.WithoutEmptyStubs([root, middle, next]));

        middle.GiveBack();
        Assert.Equal([root, middle, next], CommentTree.WithoutEmptyStubs([root, middle, next]));
        Assert.Equal((string.Empty, "Середина"), (root.Text, middle.Text));
    }
}
