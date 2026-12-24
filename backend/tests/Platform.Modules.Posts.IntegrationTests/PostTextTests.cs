namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>E14-01, ADR-0094: the text of a post for the search index — every text of its blocks, without markup.</summary>
public sealed class PostTextTests
{
    [Fact]
    public void TextOfEveryBlockComesWithoutMarkupABlockPerLine()
    {
        const string body = """
            {"version": 1, "blocks": [
              {"id": "a", "type": "header", "data": {"text": "Про <b>кот</b>ов", "level": 2}},
              {"id": "b", "type": "paragraph", "data": {"text": "Первая<br>строка &amp; вторая"}},
              {"id": "c", "type": "delimiter", "data": {}},
              {"id": "d", "type": "list", "data": {"style": "unordered", "items": ["раз", "<i>два</i>"], "levels": []}},
              {"id": "e", "type": "quote", "data": {"text": "Цитата", "caption": "Автор"}},
              {"id": "f", "type": "image", "data": {"media": "0193a2b0-0000-7000-8000-000000000000", "width": 10,
                "height": 10, "caption": ""}}
            ]}
            """;

        Assert.Equal("Про котов\nПервая строка & вторая\nраз\nдва\nЦитата\nАвтор", PostText.Of(body));
    }

    [Fact]
    public void TableCellsAreSearchableRowByRow()
    {
        // E05-28, ADR-0153: every cell's text, the heading row too, without markup; an empty cell gives no line.
        const string body = """
            {"version": 1, "blocks": [
              {"id": "t", "type": "table", "data": {"withHeadings": true, "content": [
                ["<b>Город</b>", "Жители"],
                ["Казань", ""]
              ]}}
            ]}
            """;

        Assert.Equal("Город\nЖители\nКазань", PostText.Of(body));
    }

    [Fact]
    public void EmbeddedPostGivesTheHostNoText()
    {
        // E05-20, ADR-0160: the embedded post is found by its own text, never as a part of the post that embeds it.
        const string body = """
            {"version": 1, "blocks": [
              {"id": "a", "type": "paragraph", "data": {"text": "Смотрите"}},
              {"id": "e", "type": "embeddedPost", "data": {"post": "0193a2b0-0000-7000-8000-000000000000"}}
            ]}
            """;

        Assert.Equal("Смотрите", PostText.Of(body));
    }

    [Fact]
    public void FootnoteTextIsSearchable()
    {
        // E05-27, ADR-0152: the marker has no text; the footnote's text is the author's, found by the search.
        const string body = """
            {"version": 1, "blocks": [
              {"id": "a", "type": "paragraph", "data": {"text": "Факт<sup data-footnote=\"0198c0de-1111-7222-8333-944455556661\"></sup>"}},
              {"id": "n", "type": "footnotes", "data": {"items": [
                {"id": "0198c0de-1111-7222-8333-944455556661", "text": "<i>Книга</i> о котах", "url": "https://example.test/"}
              ]}}
            ]}
            """;

        Assert.Equal("Факт\nКнига о котах", PostText.Of(body));
    }

    [Fact]
    public void FormulaSourceIsNotSearchable()
    {
        // E05-26, ADR-0151: LaTeX commands are not words a reader searches for; the text around the formula is.
        const string body = """
            {"version": 1, "blocks": [
              {"id": "a", "type": "paragraph", "data": {"text": "Теорема Пифагора"}},
              {"id": "b", "type": "formula", "data": {"latex": "a^2 + b^2 = c^2 \\quad \\text{катеты}"}}
            ]}
            """;

        Assert.Equal("Теорема Пифагора", PostText.Of(body));
    }

    [Fact]
    public void AFormulaInTheLineIsItsSourceAndGivesNoTags()
    {
        // E05-26b, ADR-0151: a sentence keeps its formula as readable LaTeX (search, excerpts, summary, audio, history);
        // a # in the source is not a hashtag.
        const string body = """
            {"version": 1, "blocks": [
              {"id": "a", "type": "paragraph", "data": {"text": "Пусть <span data-formula=\"\">x &lt; y \\#abc</span> и #тег"}}
            ]}
            """;

        Assert.Equal("Пусть x < y \\#abc и #тег", PostText.Of(body));
        Assert.Equal(["тег"], Hashtags.OfBody(body));
    }

    [Fact]
    public void CalloutWarningAndSpoilerTextIsSearchable()
    {
        // E05-17, ADR-0147: the boxes are the author's text; a spoiler is found by the site's search too, while the
        // reader's find-in-page finds it only once opened.
        const string body = """
            {"version": 1, "blocks": [
              {"id": "a", "type": "callout", "data": {"text": "Врезка <b>важно</b>"}},
              {"id": "b", "type": "warning", "data": {"text": "Осторожно"}},
              {"id": "c", "type": "spoiler", "data": {"text": "Убийца — садовник"}}
            ]}
            """;

        Assert.Equal("Врезка важно\nОсторожно\nУбийца — садовник", PostText.Of(body));
    }

    [Fact]
    public void PersonAndNumberTextIsSearchable()
    {
        // E05-19, ADR-0159: the name and the value are plain text, taken as typed (markup in them is text); the captions
        // are inline HTML without markup. A person's photo has no text.
        const string body = """
            {"version": 1, "blocks": [
              {"id": "a", "type": "person", "data": {"photo": "", "name": "Анна <Петрова>", "caption": "Главный <b>редактор</b>"}},
              {"id": "b", "type": "number", "data": {"value": "42 %", "caption": "рост за год"}},
              {"id": "c", "type": "number", "data": {"value": "×10", "caption": ""}}
            ]}
            """;

        Assert.Equal("Анна <Петрова>\nГлавный редактор\n42 %\nрост за год\n×10", PostText.Of(body));
        Assert.Equal(
            ["Анна <Петрова>\nГлавный редактор", "42 %\nрост за год", "×10"],
            PostText.Blocks(System.Text.Json.Nodes.JsonNode.Parse(body)!.AsObject()).Select(block => block.Text));
    }

    [Fact]
    public void DocumentWithoutBlocksHasNoText() => Assert.Equal(string.Empty, PostText.Of("""{"version": 1}"""));

    [Fact]
    public void DraftExcerptIsOneLineCutAtItsLength()
    {
        // E04-11, ADR-0132: the section «Черновики» shows the start of a draft's text on one line.
        var words = string.Join(' ', Enumerable.Repeat("слово", 60));
        var body = $$$"""
            {"version": 1, "blocks": [
              {"id": "a", "type": "header", "data": {"text": "Заголовок", "level": 2}},
              {"id": "b", "type": "paragraph", "data": {"text": "{{{words}}}"}}
            ]}
            """;

        var excerpt = DraftListEndpoints.ExcerptOf(body);

        Assert.InRange(excerpt.Length, DraftListEndpoints.ExcerptLength - 1, DraftListEndpoints.ExcerptLength);
        Assert.StartsWith("Заголовок слово слово", excerpt, StringComparison.Ordinal);
        Assert.EndsWith("…", excerpt, StringComparison.Ordinal);
        Assert.Equal("Коротко", DraftListEndpoints.ExcerptOf(
            """{"version": 1, "blocks": [{"id": "a", "type": "paragraph", "data": {"text": "Коротко"}}]}"""));
        Assert.Equal(string.Empty, DraftListEndpoints.ExcerptOf("""{"version": 1, "blocks": []}"""));
    }
}
