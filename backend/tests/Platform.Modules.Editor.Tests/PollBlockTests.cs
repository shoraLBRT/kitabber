using System.Text.Json;
using Platform.Modules.Editor.Blocks;
using Platform.Modules.Editor.Contracts;

namespace Platform.Modules.Editor.Tests;

/// <summary>
/// The schema of the «Опрос» block (E05-16, ADR-0146): a question, 2 to 10 options of plain text, the anonymous and
/// multiple-choice settings, and the ids the server gives, which the schema only checks for form.
/// </summary>
public sealed class PollBlockTests
{
    private readonly BlockDocumentValidator _validator = new(BlockSchemas.All(new InlineHtml()));

    [Fact]
    public void ANewPollGetsItsDefaultsInCanonicalForm()
    {
        var result = Validate("""{"question": "  Чай   или кофе? ", "options": [{"text": "Чай"}, {"text": "<b>Кофе</b>"}]}""");

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        var data = result.Document!["blocks"]![0]!["data"]!.AsObject();
        Assert.Equal(["poll", "question", "options", "anonymous", "multiple"], data.Select(p => p.Key));
        Assert.Equal(string.Empty, data["poll"]!.GetValue<string>());
        Assert.Equal("Чай или кофе?", data["question"]!.GetValue<string>());
        Assert.Equal(
            [(string.Empty, "Чай"), (string.Empty, "<b>Кофе</b>")],
            data["options"]!.AsArray().Select(o => (o!["id"]!.GetValue<string>(), o["text"]!.GetValue<string>())));
        Assert.False(data["anonymous"]!.GetValue<bool>());
        Assert.False(data["multiple"]!.GetValue<bool>());
        Assert.True(_validator.HasContent(result.Document));
    }

    [Fact]
    public void IdsAndSettingsAreKept()
    {
        var poll = Guid.CreateVersion7();
        var option = Guid.CreateVersion7();

        var result = Validate(JsonSerializer.Serialize(new
        {
            poll = poll.ToString("D"),
            question = "?",
            options = new object[] { new { id = option.ToString("D"), text = "Да" }, new { id = "", text = "Нет" } },
            anonymous = true,
            multiple = true,
        }));

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        var data = result.Document!["blocks"]![0]!["data"]!;
        Assert.Equal(poll.ToString("D"), data["poll"]!.GetValue<string>());
        Assert.Equal(option.ToString("D"), data["options"]![0]!["id"]!.GetValue<string>());
        Assert.True(data["anonymous"]!.GetValue<bool>());
        Assert.True(data["multiple"]!.GetValue<bool>());
    }

    [Fact]
    public void TenOptionsAreAcceptedAndElevenRefused()
    {
        Assert.True(Validate(Options(BlockSchemas.PollMaxOptions)).IsValid);

        var result = Validate(Options(BlockSchemas.PollMaxOptions + 1));

        Assert.Contains(result.Errors, e => e.Path == "blocks[0].data.options");
    }

    [Theory]
    [InlineData("""{"question": "", "options": [{"text": "a"}, {"text": "b"}]}""", "blocks[0].data.question")]
    [InlineData("""{"options": [{"text": "a"}, {"text": "b"}]}""", "blocks[0].data.question")]
    [InlineData("""{"question": "?", "options": [{"text": "a"}]}""", "blocks[0].data.options")]
    [InlineData("""{"question": "?", "options": [{"text": "a"}, {"text": "  "}]}""", "blocks[0].data.options[1].text")]
    [InlineData("""{"question": "?", "options": [{"text": "Да"}, {"text": "да"}]}""", "blocks[0].data.options[1].text")]
    [InlineData("""{"question": "?", "options": [{"text": "a"}, {"text": "b", "votes": 5}]}""", "blocks[0].data.options[1].votes")]
    [InlineData("""{"question": "?", "options": [{"id": "x", "text": "a"}, {"text": "b"}]}""", "blocks[0].data.options[0].id")]
    [InlineData("""{"question": "?", "options": [{"text": "a"}, {"text": "b"}], "anonymous": "yes"}""", "blocks[0].data.anonymous")]
    [InlineData("""{"question": "?", "poll": "1", "options": [{"text": "a"}, {"text": "b"}]}""", "blocks[0].data.poll")]
    public void ABlockOutsideTheSchemaIsRefused(string data, string path)
    {
        var result = Validate(data);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Path == path);
    }

    [Fact]
    public void TwoOptionsCannotShareAnId()
    {
        var id = Guid.CreateVersion7().ToString("D");

        var result = Validate($$"""{"question": "?", "options": [{"id": "{{id}}", "text": "a"}, {"id": "{{id}}", "text": "b"}]}""");

        Assert.Contains(result.Errors, e => e.Path == "blocks[0].data.options[1].id");
    }

    [Fact]
    public void AnOptionLongerThanTheLimitIsRefused()
    {
        var result = Validate(JsonSerializer.Serialize(new
        {
            question = "?",
            options = new object[] { new { text = "a" }, new { text = new string('б', BlockSchemas.PollOptionMaxLength + 1) } },
        }));

        Assert.Contains(result.Errors, e => e.Path == "blocks[0].data.options[1].text");
    }

    private static string Options(int count) => JsonSerializer.Serialize(new
    {
        question = "?",
        options = Enumerable.Range(1, count).Select(i => new { text = $"Вариант {i}" }).ToArray(),
    });

    private BlockDocumentResult Validate(string data) =>
        _validator.Validate(JsonDocument.Parse($$"""{"version": 1, "blocks": [{"id": "p1", "type": "poll", "data": {{data}}}]}""").RootElement);
}
