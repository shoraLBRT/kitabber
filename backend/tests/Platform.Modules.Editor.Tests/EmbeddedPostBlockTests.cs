using System.Text.Json;
using Platform.Modules.Editor.Blocks;
using Platform.Modules.Editor.Contracts;

namespace Platform.Modules.Editor.Tests;

/// <summary>
/// The schema of the «Встроенный пост» block (E05-20, ADR-0160): the id of a post alone, in its canonical form; the
/// card is the Posts module's to draw when the post is read.
/// </summary>
public sealed class EmbeddedPostBlockTests
{
    private const string _post = "0198c0de-1111-7222-8333-944455556661";

    private readonly BlockDocumentValidator _validator = new(BlockSchemas.All(new InlineHtml()));

    [Fact]
    public void BlockKeepsTheIdAloneInItsCanonicalForm()
    {
        var result = Validate($$"""{"post": "{{_post.ToUpperInvariant()}}"}""");

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        var data = result.Document!["blocks"]![0]!["data"]!.AsObject();
        Assert.Equal(_post, data["post"]!.GetValue<string>());
        Assert.Equal(["post"], data.Select(p => p.Key));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"post": ""}""")]
    [InlineData("""{"post": "https://site.test/anna/0198c0de-1111-7222-8333-944455556661-koty"}""")]
    [InlineData("""{"post": "00000000-0000-0000-0000-000000000000"}""")]
    [InlineData("""{"post": 42}""")]
    public void BlockWithoutAnIdIsRefused(string data)
    {
        var result = Validate(data);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Path == "blocks[0].data.post");
    }

    private BlockDocumentResult Validate(string data) =>
        _validator.Validate(JsonDocument.Parse($$"""{"version": 1, "blocks": [{"id": "e1", "type": "embeddedPost", "data": {{data}}}]}""").RootElement);
}
