using System.Text.Json.Nodes;

namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>
/// E07-09 (FR-POST, ADR-0156): a version holds what the post held; an edit after the first publication marks the post
/// «изменено»; the text of each block is what the history compares; a rollback never changes a poll the post has now.
/// </summary>
public sealed class PostVersionRulesTests
{
    private static readonly DateTimeOffset _now = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid _author = Guid.CreateVersion7(_now);
    private static readonly Guid _blog = Guid.CreateVersion7(_now.AddSeconds(1));

    [Fact]
    public void EditingADraftNeverPublishedDoesNotMarkItEdited()
    {
        var post = Post.CreateDraft(_author, _blog, "Черновик", PostFactory.Body("Текст."), _now);

        post.Edit(_blog, "Черновик", PostFactory.Body("Другой текст."), _now.AddMinutes(1));

        Assert.Null(post.EditedAt);
    }

    [Fact]
    public void EditingAPublishedPostMarksItEditedAndPublishingDoesNot()
    {
        var post = Post.CreateDraft(_author, _blog, "Про котов", PostFactory.Body("Текст."), _now);
        post.Publish(_now);
        Assert.Null(post.EditedAt);

        post.Edit(_blog, "Про котов", PostFactory.Body("Новый текст."), _now.AddHours(1));
        Assert.Equal(_now.AddHours(1), post.EditedAt);

        post.Unpublish(_now.AddHours(2));
        post.Publish(_now.AddHours(3));
        Assert.Equal(_now.AddHours(1), post.EditedAt);
    }

    [Fact]
    public void AVersionHoldsWhatThePostHeld()
    {
        var post = Post.CreateDraft(_author, _blog, "Про котов", PostFactory.Body("Текст."), _now);
        var cover = Guid.CreateVersion7(_now);
        post.Configure(cover, Contracts.PostCommentPolicy.Subscribers);
        post.Publish(_now);

        var version = PostVersion.Of(post, 3, PostVersionKind.Restored, _now.AddHours(1), restoredFrom: 1);

        Assert.Equal(
            (post.Id, 3, "Про котов", post.Body, (Guid?)cover, Contracts.PostCommentPolicy.Subscribers, post.Revision, 1),
            (version.PostId, version.Number, version.Title, version.Body, version.CoverMediaId, version.CommentPolicy,
                version.Revision, version.RestoredFrom));
        Assert.Null(PostVersion.Of(post, 4, PostVersionKind.Edited, _now, restoredFrom: 2).RestoredFrom);
    }

    [Fact]
    public void EachBlockHasItsPlainText()
    {
        var body = JsonNode.Parse("""
            {"version":1,"blocks":[
              {"id":"a","type":"paragraph","data":{"text":"Про <b>ко</b>тов &amp; собак"}},
              {"id":"b","type":"image","data":{"file":{"id":"x"},"caption":""}},
              {"id":"c","type":"list","data":{"style":"unordered","items":["Один","Два"]}},
              {"id":"d","type":"poll","data":{"poll":"","question":"Чай?","options":[{"id":"","text":"Да"},{"id":"","text":"Нет"}]}}
            ]}
            """)!.AsObject();

        var blocks = PostText.Blocks(body);

        Assert.Equal(
            [
                new BlockText("a", "paragraph", "Про котов & собак"),
                new BlockText("b", "image", string.Empty),
                new BlockText("c", "list", "Один\nДва"),
                new BlockText("d", "poll", "Чай?\nДа\nНет"),
            ],
            blocks);
    }

    [Fact]
    public void ARollbackKeepsThePollsThePostHasNow()
    {
        var poll = Guid.CreateVersion7(_now);
        var gone = Guid.CreateVersion7(_now.AddSeconds(1));
        var version = JsonNode.Parse($$$"""
            {"version":1,"blocks":[
              {"id":"p","type":"poll","data":{"poll":"{{{poll}}}","question":"Старый вопрос","options":[]}},
              {"id":"q","type":"poll","data":{"poll":"{{{gone}}}","question":"Удалённый","options":[]}}
            ]}
            """)!.AsObject();
        var current = JsonNode.Parse($$$"""
            {"version":1,"blocks":[
              {"id":"p","type":"poll","data":{"poll":"{{{poll}}}","question":"Вопрос сейчас","options":[{"id":"o","text":"Да"}]}}
            ]}
            """)!.AsObject();

        PostPollBlocks.KeepCurrent(version, current);

        var blocks = version["blocks"]!.AsArray();
        Assert.Equal("Вопрос сейчас", blocks[0]!["data"]!["question"]!.GetValue<string>());
        Assert.Equal("Удалённый", blocks[1]!["data"]!["question"]!.GetValue<string>());
        Assert.True(PostPollBlocks.PollIds(version).SetEquals([poll, gone]));
        Assert.Empty(PostPollBlocks.PollIds(current).Except(PostPollBlocks.PollIds(version)));
    }
}
