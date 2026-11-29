namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>E05-21, ADR-0148: the blogs a post's text mentions, each once, in the order of the text, at most 20 notified.</summary>
public sealed class PostMentionsTests
{
    private static string Mention(Guid id) => $"<a data-mention=\\\"{id}\\\"></a>";

    [Fact]
    public void MentionsAreTheBlogsOfTheTextFieldsEachOnceInOrder()
    {
        var (a, b, c) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        var body = $$$"""
            {"version": 1, "blocks": [
              {"id": "h", "type": "header", "data": {"text": "{{{Mention(b)}}}", "level": 2}},
              {"id": "l", "type": "list", "data": {"style": "unordered", "items": ["{{{Mention(a)}}} и {{{Mention(b)}}}"]}},
              {"id": "q", "type": "quote", "data": {"text": "x", "caption": "{{{Mention(c)}}}"}},
              {"id": "k", "type": "code", "data": {"code": "{{{Mention(Guid.CreateVersion7())}}}", "language": "xml"}}
            ]}
            """;

        Assert.Equal([b, a, c], PostMentions.OfBody(body));
    }

    [Fact]
    public void OnlyTheFirstTwentyBlogsNotify()
    {
        var ids = Enumerable.Range(0, 25).Select(_ => Guid.CreateVersion7()).ToList();
        var body = $$$"""{"version": 1, "blocks": [{"id": "p", "type": "paragraph", "data": {"text": "{{{string.Concat(ids.Select(Mention))}}}"}}]}""";

        Assert.Equal(ids.Take(PostMentions.MaxNotifiedPerPost), PostMentions.Notified(body));
        Assert.Equal(25, PostMentions.OfBody(body).Count);
    }
}
