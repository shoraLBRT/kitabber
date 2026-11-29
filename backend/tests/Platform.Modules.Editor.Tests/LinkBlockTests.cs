using System.Text.Json;
using Platform.Modules.Editor.Blocks;
using Platform.Modules.Editor.Contracts;

namespace Platform.Modules.Editor.Tests;

/// <summary>The schema of the «Ссылка-карточка» block (E05-13, ADR-0144); the server fills it on saving a post.</summary>
public sealed class LinkBlockTests
{
    private readonly BlockDocumentValidator _validator = new(BlockSchemas.All(new InlineHtml()));

    [Fact]
    public void APlainAddressGetsEmptyCardFields()
    {
        var result = Validate("""{"url": "https://example.com/page"}""");

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        Assert.Equal(
            """{"url":"https://example.com/page","title":"","description":"","siteName":"","image":""}""",
            result.Document!["blocks"]![0]!["data"]!.ToJsonString());
    }

    [Fact]
    public void ACardKeepsItsTextPlainAndItsPictureAsAFileId()
    {
        var result = Validate("""
            {"url": "https://example.com/page", "title": " Заголовок\n <b>страницы</b> ", "description": "Описание",
             "siteName": "Example", "image": "0193A6C4-0000-7000-8000-000000000001"}
            """);

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        var data = result.Document!["blocks"]![0]!["data"]!;
        Assert.Equal("Заголовок <b>страницы</b>", data["title"]!.GetValue<string>());
        Assert.Equal("0193a6c4-0000-7000-8000-000000000001", data["image"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("""{"url": "javascript:alert(1)"}""", "blocks[0].data.url")]
    [InlineData("""{"url": "https://user@example.com/"}""", "blocks[0].data.url")]
    [InlineData("""{"title": "Без ссылки"}""", "blocks[0].data.url")]
    [InlineData("""{"url": "https://example.com/", "image": "https://evil.test/picture.png"}""", "blocks[0].data.image")]
    [InlineData("""{"url": "https://example.com/", "image": null}""", "blocks[0].data.image")]
    [InlineData("""{"url": "https://example.com/", "html": "<iframe>"}""", "blocks[0].data.html")]
    public void ABlockOutsideTheSchemaIsRefused(string data, string path)
    {
        var result = Validate(data);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Path == path);
    }

    [Fact]
    public void ATitleLongerThanAPreviewsIsRefused()
    {
        var title = new string('а', BlockSchemas.LinkTitleMaxLength + 1);

        var result = Validate($$"""{"url": "https://example.com/", "title": "{{title}}"}""");

        Assert.Contains(result.Errors, e => e.Path == "blocks[0].data.title");
    }

    private BlockDocumentResult Validate(string data) =>
        _validator.Validate(JsonDocument.Parse($$"""{"version": 1, "blocks": [{"id": "l1", "type": "link", "data": {{data}}}]}""").RootElement);
}
