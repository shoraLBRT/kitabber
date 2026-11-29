using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Time.Testing;
using Platform.Modules.Media.Gifs;

namespace Platform.Modules.Media.IntegrationTests.Gifs;

/// <summary>
/// E06-11 (ADR-0162): a signed reference gives back the GIF it was signed for until it expires; a changed, foreign or
/// expired one gives nothing. Without the provider's key the feature is off.
/// </summary>
public sealed class GifRefsTests
{
    private static readonly GifItem _gif = new(
        "1234567", "Кот", new Uri("https://media.tenor.com/a/tiny.gif"), new Uri("https://media.tenor.com/a/full.gif"), 498, 280);

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));

    [Fact]
    public void ASignedReferenceGivesTheGifBack()
    {
        var refs = Refs("key");

        Assert.Equal(_gif, refs.Read(refs.Sign(_gif)));
    }

    [Fact]
    public void AnExpiredReferenceGivesNothing()
    {
        var refs = Refs("key");
        var reference = refs.Sign(_gif);

        _time.Advance(GifSettings.RefLifetime + TimeSpan.FromSeconds(1));

        Assert.Null(refs.Read(reference));
    }

    [Fact]
    public void AReferenceOfAnotherKeyGivesNothing() => Assert.Null(Refs("other").Read(Refs("key").Sign(_gif)));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("a.b.c")]
    [InlineData("!!!.???")]
    public void AMadeUpReferenceGivesNothing(string? reference) => Assert.Null(Refs("key").Read(reference));

    [Fact]
    public void AChangedReferenceGivesNothing()
    {
        var refs = Refs("key");
        var reference = refs.Sign(_gif);
        var other = refs.Sign(_gif with { Original = new Uri("https://media.tenor.com/b/full.gif") });

        // The body of one with the signature of the other.
        Assert.Null(refs.Read(other.Split('.')[0] + "." + reference.Split('.')[1]));
    }

    [Theory]
    [InlineData("Tenor", null, false)]
    [InlineData("Tenor", "", false)]
    [InlineData("Tenor", "key", true)]
    [InlineData("Fake", null, true)]
    [InlineData(null, null, false)]
    public void TheFeatureIsOnWithTheFakeOrWithAKey(string? provider, string? key, bool enabled)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [GifSettings.ProviderKey] = provider,
            [GifSettings.ApiKeyKey] = key,
        }).Build();

        Assert.Equal(enabled, GifSettings.Read(configuration).Enabled);
    }

    [Fact]
    public void APageOverTheMostStopsTheHost()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [GifSettings.PageSizeKey] = "51",
        }).Build();

        Assert.Throws<InvalidOperationException>(() => GifSettings.Read(configuration));
    }

    private GifRefs Refs(string key) =>
        new(new GifSettings(GifProviderKind.Tenor, key, 24, TimeSpan.FromSeconds(5), 1024, 100), _time);
}
