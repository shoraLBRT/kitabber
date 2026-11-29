using System.Text.Json.Nodes;

namespace Platform.Modules.Posts.IntegrationTests;

/// <summary>
/// E07-15, ADR-0154: the reading time of a post — its words at 200 a minute and 12 seconds for every picture, video and
/// embed, rounded to whole minutes.
/// </summary>
public sealed class ReadingTimeTests
{
    [Fact]
    public void WordsAreReadAtTwoHundredAMinute()
    {
        Assert.Equal(2, ReadingTime.Minutes(Body(Paragraph(Words(400)))));
        Assert.Equal(3, ReadingTime.Minutes(Body(Paragraph(Words(250)), Paragraph(Words(250)))));
    }

    [Fact]
    public void AShortPostReadsInNoMinutes()
    {
        Assert.Equal(0, ReadingTime.Minutes(Body(Paragraph(Words(99)))));
        Assert.Equal(1, ReadingTime.Minutes(Body(Paragraph(Words(100)))));
        Assert.Equal(0, ReadingTime.Minutes(null));
        Assert.Equal(0, ReadingTime.Minutes([]));
    }

    [Fact]
    public void MarkupIsNotCountedAsWords()
    {
        // 200 words in bold with line breaks between them are still 200 words.
        Assert.Equal(1, ReadingTime.Minutes(Body(Paragraph(string.Join("<br>", Enumerable.Repeat("<b>слово</b>", 200))))));
    }

    [Fact]
    public void EveryPictureVideoAndEmbedAddsTwelveSeconds()
    {
        // 150 words are 45 seconds; with a picture, a video, an embed and a gallery of two, 105 seconds: 2 minutes.
        var body = Body(
            Paragraph(Words(150)),
            Block("image", []),
            Block("video", []),
            Block("embed", []),
            Block("gallery", new JsonObject { ["items"] = new JsonArray(new JsonObject(), new JsonObject()) }));

        Assert.Equal(2, ReadingTime.Minutes(body));
        Assert.Equal(1, ReadingTime.Minutes(Body(Paragraph(Words(150)))));
    }

    private static string Words(int count) => string.Join(' ', Enumerable.Repeat("слово", count));

    private static JsonObject Paragraph(string text) => Block("paragraph", new JsonObject { ["text"] = text });

    private static JsonObject Block(string type, JsonObject data) => new() { ["type"] = type, ["data"] = data };

    private static JsonObject Body(params JsonObject[] blocks) =>
        new() { ["version"] = 1, ["blocks"] = new JsonArray([.. blocks]) };
}
