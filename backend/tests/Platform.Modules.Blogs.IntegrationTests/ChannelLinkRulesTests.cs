using Platform.Modules.Blogs.Channels;

namespace Platform.Modules.Blogs.IntegrationTests;

/// <summary>E19-03 (FR-TG-1, ADR-0238): the one-time link codes, apart from the database.</summary>
public sealed class ChannelLinkRulesTests
{
    [Fact]
    public void ACodeIsTwelveUnambiguousCharactersInGroupsOfFour()
    {
        var codes = Enumerable.Range(0, 200).Select(_ => ChannelLinkRules.NewCode()).ToList();

        Assert.All(codes, code =>
        {
            Assert.Matches("^[A-Z2-9]{4}-[A-Z2-9]{4}-[A-Z2-9]{4}$", code);
            Assert.DoesNotContain(code.Replace("-", string.Empty, StringComparison.Ordinal), c => "01IO".Contains(c, StringComparison.Ordinal));
            Assert.Equal([code], ChannelLinkRules.CodesIn(code));
        });
        Assert.Equal(codes.Count, codes.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void ACodeIsFoundAnywhereInThePostInAnyCase()
    {
        Assert.Equal(["K7QD-3MZP-WX4H"], ChannelLinkRules.CodesIn("Привязываю канал: k7qd-3mzp-wx4h — это я."));
        Assert.Equal(["K7QD-3MZP-WX4H", "AAAA-BBBB-CCCC"], ChannelLinkRules.CodesIn("K7QD-3MZP-WX4H\nAAAA-BBBB-CCCC K7QD-3MZP-WX4H"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Просто пост без кода")]
    [InlineData("XK7QD-3MZP-WX4H")]
    [InlineData("K7QD-3MZP-WX4H9")]
    [InlineData("K7QD-3MZP-WX4")]
    [InlineData("K0QD-3MZP-WX4H")]
    [InlineData("KIQD-3MZP-WX4H")]
    public void SomethingElseIsNotACode(string? text) => Assert.Empty(ChannelLinkRules.CodesIn(text));

    [Fact]
    public void AMessageNamesAFewCodesAtMost()
    {
        var text = string.Join(' ', Enumerable.Range(0, 10).Select(_ => ChannelLinkRules.NewCode()));

        Assert.Equal(ChannelLinkRules.MaxCodesPerMessage, ChannelLinkRules.CodesIn(text).Count);
    }

    [Fact]
    public void ARequestTakesTheFirstChannelBeforeItExpires()
    {
        var now = new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
        var request = ChannelLinkRequest.Create(Guid.CreateVersion7(), Guid.CreateVersion7(), now);
        var late = ChannelLinkRequest.Create(Guid.CreateVersion7(), Guid.CreateVersion7(), now);

        Assert.True(request.See("-1001", " Канал ", ChannelLinkRules.ChannelUrl("@mine"), now.AddMinutes(5)));
        Assert.False(request.See("-1002", "Чужой", null, now.AddMinutes(6)));
        Assert.False(late.See("-1003", "Поздно", null, now + ChannelLinkRules.CodeLifetime));

        Assert.Equal("-1001", request.Channel);
        Assert.Equal("Канал", request.ChannelTitle);
        Assert.Equal("https://t.me/mine", request.ChannelUrl);
        Assert.Null(late.Channel);
        Assert.Null(ChannelLinkRules.ChannelUrl(null));
    }
}
