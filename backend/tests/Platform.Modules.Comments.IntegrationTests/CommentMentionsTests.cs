namespace Platform.Modules.Comments.IntegrationTests;

/// <summary>E09-11 (ADR-0165): the stored form of a mention in a comment, the ones that notify, the plain text. No database.</summary>
public sealed class CommentMentionsTests
{
    private static readonly Guid _anna = Guid.Parse("0193a1b2-0000-7000-8000-00000000000a");
    private static readonly Guid _boris = Guid.Parse("0193a1b2-0000-7000-8000-00000000000b");

    [Fact]
    public void MentionKeepsTheIdAloneAndOtherMarkupStaysText()
    {
        var text = CommentMentions.Normalize(
            $"<a data-mention=\"{_anna.ToString("D").ToUpperInvariant()}\">@Анна</a>, <a data-mention=\"x\">y</a> <b>!</b>");

        Assert.Equal($"{CommentMentions.Markup(_anna)}, <a data-mention=\"x\">y</a> <b>!</b>", text);
        Assert.Equal("<a data-mention=\"0193a1b2-0000-7000-8000-00000000000a\"></a>", CommentMentions.Markup(_anna));
    }

    [Fact]
    public void CleanTextStoresTheMentions()
    {
        Assert.Equal(
            $"Привет, {CommentMentions.Markup(_anna)}",
            CommentRules.CleanText($"  Привет, <a data-mention=\"{_anna}\">@Кто-то</a>  "));
    }

    [Fact]
    public void FirstTenDistinctBlogsNotifyInTheOrderOfTheText()
    {
        var many = Enumerable.Range(1, 12).Select(i => Guid.CreateVersion7(DateTimeOffset.UnixEpoch.AddDays(i))).ToList();
        var text = string.Concat(
            CommentMentions.Markup(_boris), CommentMentions.Markup(_anna), CommentMentions.Markup(_boris),
            string.Concat(many.Select(CommentMentions.Markup)));

        Assert.Equal([_boris, _anna], CommentMentions.OfText(text).Take(2));
        Assert.Equal(14, CommentMentions.OfText(text).Count);
        Assert.Equal(
            [_boris, _anna, .. many.Take(CommentMentions.MaxNotifiedPerComment - 2)], CommentMentions.Notified(text));
        Assert.Empty(CommentMentions.OfText(null));
    }

    [Fact]
    public void PlainTextNamesTheBlogsAsTheyAreNow()
    {
        var gone = Guid.CreateVersion7();
        var mentions = new Dictionary<Guid, CommentMentionView>
        {
            [_anna] = new(_anna, " Анна ", "anna"),
            [_boris] = new(_boris, null, "boris"),
        };

        Assert.Equal(
            "@Анна, @boris и удалённый аккаунт",
            CommentMentions.PlainText(
                $"{CommentMentions.Markup(_anna)}, {CommentMentions.Markup(_boris)} и {CommentMentions.Markup(gone)}",
                mentions));
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("пет", true)]
    [InlineData("АН", true)]
    [InlineData("ann", true)]
    [InlineData("нна", false)]
    public void ParticipantAnswersAWordOfTheNameOrTheNickname(string query, bool matches)
    {
        Assert.Equal(matches, ParticipantEndpoints.Matches(new ParticipantView(_anna, "Анна Петрова", "anna"), query));
    }
}
