using System.Text.Json;
using Platform.Modules.Editor.Blocks;
using Platform.Modules.Editor.Contracts;

namespace Platform.Modules.Editor.Tests;

/// <summary>
/// The schemas of the «Персона» and «Число» blocks (E05-19, ADR-0159): a person is an optional photo, a name in plain
/// text and a caption in inline HTML; a number is a short value in plain text and a caption in inline HTML.
/// </summary>
public sealed class PersonNumberBlockTests
{
    private const string _photo = "0198c0de-1111-7222-8333-944455556661";

    private readonly BlockDocumentValidator _validator = new(BlockSchemas.All(new InlineHtml()));

    [Fact]
    public void PersonKeepsItsPhotoNameAndCaption()
    {
        var result = Validate("person", $$"""{"photo": "{{_photo}}", "name": "  Анна\tПетрова ", "caption": "Главный <b>редактор</b>"}""");

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        var data = result.Document!["blocks"]![0]!["data"]!;
        Assert.Equal(_photo, data["photo"]!.GetValue<string>());
        Assert.Equal("Анна Петрова", data["name"]!.GetValue<string>());
        Assert.Equal("Главный <b>редактор</b>", data["caption"]!.GetValue<string>());
    }

    [Fact]
    public void PersonWithoutPhotoAndCaptionIsANameAlone()
    {
        var result = Validate("person", """{"name": "Анна"}""");

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        var data = result.Document!["blocks"]![0]!["data"]!;
        Assert.Equal(string.Empty, data["photo"]!.GetValue<string>());
        Assert.Equal(string.Empty, data["caption"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("""{"name": ""}""", "name")]
    [InlineData("""{"name": "   "}""", "name")]
    [InlineData("""{"caption": "Редактор"}""", "name")]
    [InlineData("""{"name": "Анна", "photo": "not-a-file"}""", "photo")]
    [InlineData("""{"name": 42}""", "name")]
    public void PersonWithoutANameOrWithABadPhotoIsRefused(string data, string field)
    {
        var result = Validate("person", data);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Path == $"blocks[0].data.{field}");
    }

    [Fact]
    public void PersonNameAndCaptionHaveTheirLimits()
    {
        var longest = Validate(new { name = new string('а', BlockSchemas.PersonNameMaxLength), caption = new string('б', BlockSchemas.ImageCaptionMaxLength) }, "person");
        var longName = Validate(new { name = new string('а', BlockSchemas.PersonNameMaxLength + 1) }, "person");
        var longCaption = Validate(new { name = "Анна", caption = new string('б', BlockSchemas.ImageCaptionMaxLength + 1) }, "person");

        Assert.True(longest.IsValid, string.Join("; ", longest.Errors));
        Assert.Contains(longName.Errors, e => e.Path == "blocks[0].data.name");
        Assert.Contains(longCaption.Errors, e => e.Path == "blocks[0].data.caption");
    }

    [Fact]
    public void MarkupInANameIsTextAndRawHtmlOfACaptionIsCleaned()
    {
        const string caption = """<script>alert(1)</script><img src=x onerror=alert(1)><b onclick="x()">да</b>""";
        var paragraph = Validate(new { text = caption }, "paragraph");

        var result = Validate(new { name = "<b>Анна</b>", caption }, "person");

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        var data = result.Document!["blocks"]![0]!["data"]!;
        Assert.Equal("<b>Анна</b>", data["name"]!.GetValue<string>());
        Assert.Equal(paragraph.Document!["blocks"]![0]!["data"]!["text"]!.GetValue<string>(), data["caption"]!.GetValue<string>());
        Assert.DoesNotContain("onerror", data["caption"]!.GetValue<string>(), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("42 %")]
    [InlineData("1,3 млн ₽")]
    [InlineData("×10")]
    [InlineData("−7 °C")]
    public void NumberKeepsItsValueAndCaption(string value)
    {
        var result = Validate(new { value, caption = "рост <i>за год</i>" }, "number");

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        var data = result.Document!["blocks"]![0]!["data"]!;
        Assert.Equal(value, data["value"]!.GetValue<string>());
        Assert.Equal("рост <i>за год</i>", data["caption"]!.GetValue<string>());
    }

    [Fact]
    public void NumberWithoutCaptionIsTheValueAlone()
    {
        var result = Validate("number", """{"value": " 42\n%"}""");

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        var data = result.Document!["blocks"]![0]!["data"]!;
        Assert.Equal("42 %", data["value"]!.GetValue<string>());
        Assert.Equal(string.Empty, data["caption"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("""{"value": ""}""")]
    [InlineData("""{"value": " \t "}""")]
    [InlineData("""{"caption": "рост"}""")]
    [InlineData("""{"value": 42}""")]
    public void NumberWithoutAValueIsRefused(string data)
    {
        var result = Validate("number", data);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Path == "blocks[0].data.value");
    }

    [Fact]
    public void NumberValueIsShort()
    {
        var longest = Validate(new { value = new string('9', BlockSchemas.NumberValueMaxLength) }, "number");
        var tooLong = Validate(new { value = new string('9', BlockSchemas.NumberValueMaxLength + 1) }, "number");

        Assert.True(longest.IsValid, string.Join("; ", longest.Errors));
        Assert.Contains(tooLong.Errors, e => e.Path == "blocks[0].data.value");
    }

    private BlockDocumentResult Validate(object data, string type) => Validate(type, JsonSerializer.Serialize(data));

    private BlockDocumentResult Validate(string type, string data) =>
        _validator.Validate(JsonDocument.Parse($$"""{"version": 1, "blocks": [{"id": "p1", "type": "{{type}}", "data": {{data}}}]}""").RootElement);
}
