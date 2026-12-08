using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Platform.Modules.Preferences.IntegrationTests;

/// <summary>E04-08: the rules of the settings and their model. No database.</summary>
public sealed class PreferenceRulesTests
{
    [Theory]
    [InlineData("system", ThemeChoice.System)]
    [InlineData("light", ThemeChoice.Light)]
    [InlineData(" Dark ", ThemeChoice.Dark)]
    public void KnownThemeIsTaken(string name, ThemeChoice theme) =>
        Assert.Equal(theme, PreferenceRules.ParseTheme(name));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("sepia")]
    public void UnknownThemeIsRefused(string? name) => Assert.Null(PreferenceRules.ParseTheme(name));

    [Fact]
    public void ThemeNamesGoBothWays()
    {
        foreach (var theme in Enum.GetValues<ThemeChoice>())
        {
            Assert.Equal(theme, PreferenceRules.ParseTheme(PreferenceRules.NameOf(theme)));
        }
    }

    [Fact]
    public void NewAccountFollowsTheSystemTheme()
    {
        var account = Guid.CreateVersion7();

        var preferences = AccountPreferences.For(account);

        Assert.Equal(account, preferences.AccountId);
        Assert.Equal(ThemeChoice.System, preferences.Theme);
        Assert.Throws<ArgumentException>(() => AccountPreferences.For(Guid.Empty));
    }

    /// <summary>E02-09 (#212): the values are the design tokens, nothing else.</summary>
    [Fact]
    public void ReadingFontsAndSizesAreTheTokens()
    {
        using var tokens = JsonDocument.Parse(File.ReadAllText(TokensPath()));
        var font = tokens.RootElement.GetProperty("font");
        var sizes = font.GetProperty("size").EnumerateObject()
            .Where(size => size.Name.StartsWith("reading-", StringComparison.Ordinal))
            .Select(size => size.Name["reading-".Length..]);

        Assert.Equal(Enum.GetValues<ReadingSize>().Select(PreferenceRules.NameOf), sizes);
        foreach (var name in Enum.GetValues<ReadingFont>().Select(PreferenceRules.NameOf))
        {
            Assert.True(font.GetProperty("family").TryGetProperty(name, out _), name);
        }
    }

    [Fact]
    public void ReadingNamesGoBothWaysAndOthersAreRefused()
    {
        foreach (var font in Enum.GetValues<ReadingFont>())
        {
            Assert.Equal(font, PreferenceRules.ParseReadingFont(PreferenceRules.NameOf(font)));
        }

        foreach (var size in Enum.GetValues<ReadingSize>())
        {
            Assert.Equal(size, PreferenceRules.ParseReadingSize(PreferenceRules.NameOf(size)));
        }

        Assert.Null(PreferenceRules.ParseReadingFont("mono"));
        Assert.Null(PreferenceRules.ParseReadingFont(null));
        Assert.Null(PreferenceRules.ParseReadingSize("2"));
        Assert.Null(PreferenceRules.ParseReadingSize(null));
    }

    private static string TokensPath([CallerFilePath] string file = "") =>
        Path.Combine(Path.GetDirectoryName(file)!, "..", "..", "..", "brand", "tokens.json");

    [Theory]
    [InlineData("popular", HomeFeed.Popular)]
    [InlineData(" Fresh ", HomeFeed.Fresh)]
    [InlineData("my", HomeFeed.My)]
    public void KnownHomeFeedIsTaken(string name, HomeFeed feed) =>
        Assert.Equal(feed, PreferenceRules.ParseHomeFeed(name));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("best")]
    public void UnknownHomeFeedIsRefused(string? name) => Assert.Null(PreferenceRules.ParseHomeFeed(name));

    [Fact]
    public void HomeFeedNamesGoBothWays()
    {
        foreach (var feed in Enum.GetValues<HomeFeed>())
        {
            Assert.Equal(feed, PreferenceRules.ParseHomeFeed(PreferenceRules.NameOf(feed)));
        }
    }

    [Fact]
    public void NewAccountOpensPopularAndAutoplaysVideo()
    {
        var preferences = AccountPreferences.For(Guid.CreateVersion7());

        Assert.Equal(HomeFeed.Popular, preferences.HomeFeed);
        Assert.True(preferences.AutoplayVideo);
    }

    [Fact]
    public void NewAccountDoesNotHideViewedPosts() =>
        Assert.False(AccountPreferences.For(Guid.CreateVersion7()).HideViewed);
}
