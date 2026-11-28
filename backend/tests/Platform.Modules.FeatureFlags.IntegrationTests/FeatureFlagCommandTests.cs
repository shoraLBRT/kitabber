namespace Platform.Modules.FeatureFlags.IntegrationTests;

/// <summary>Flags set explicitly by a test, in memory: the rules of the command without a database.</summary>
internal sealed class InMemoryFeatureFlags(params (string Name, bool Enabled)[] set) : IFeatureFlags
{
    public Dictionary<string, bool> Values { get; } =
        FeatureFlagCatalog.All.ToDictionary(f => f.Name, f => set.FirstOrDefault(s => s.Name == f.Name).Enabled);

    public Task<IReadOnlyDictionary<string, bool>> GetAllAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<string, bool>>(new Dictionary<string, bool>(Values));

    public Task<bool> SetAsync(string name, bool enabled, CancellationToken cancellationToken)
    {
        if (!Values.ContainsKey(name))
        {
            return Task.FromResult(false);
        }

        Values[name] = enabled;
        return Task.FromResult(true);
    }
}

/// <summary>
/// E01-14: the operator's command <c>flags</c> (ADR-0125) — the list of every flag, a switch on and off, and a refused
/// unknown flag or wrong command. The command on the real database is in <see cref="FeatureFlagApiTests"/>.
/// </summary>
public sealed class FeatureFlagCommandTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ListShowsEveryFlagOfTheCatalogWithItsValue()
    {
        var flags = new InMemoryFeatureFlags((FeatureFlagCatalog.PostEdit, true));
        using var output = new StringWriter();

        var exit = await FeatureFlagCommand.RunAsync(flags, [], output, TextWriter.Null, Ct);

        Assert.Equal(0, exit);
        var lines = output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(FeatureFlagCatalog.All.Count, lines.Length);
        Assert.StartsWith("postEdit: on", lines.Single(l => l.StartsWith("postEdit", StringComparison.Ordinal)), StringComparison.Ordinal);
        Assert.StartsWith("postReport: off", lines.Single(l => l.StartsWith("postReport", StringComparison.Ordinal)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SetTurnsAFlagOnAndOff()
    {
        var flags = new InMemoryFeatureFlags();

        Assert.Equal(0, await FeatureFlagCommand.RunAsync(flags, ["set", "postReport", "on"], TextWriter.Null, TextWriter.Null, Ct));
        Assert.True(flags.Values[FeatureFlagCatalog.PostReport]);

        Assert.Equal(0, await FeatureFlagCommand.RunAsync(flags, ["set", "postReport", "off"], TextWriter.Null, TextWriter.Null, Ct));
        Assert.False(flags.Values[FeatureFlagCatalog.PostReport]);
    }

    [Fact]
    public async Task UnknownFlagIsRefusedAndNamesTheKnownOnes()
    {
        var flags = new InMemoryFeatureFlags();
        using var error = new StringWriter();

        var exit = await FeatureFlagCommand.RunAsync(flags, ["set", "postEditt", "on"], TextWriter.Null, error, Ct);

        Assert.Equal(2, exit);
        Assert.Contains("Unknown flag 'postEditt'", error.ToString(), StringComparison.Ordinal);
        Assert.Contains("postEdit", error.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("postEditt", flags.Values.Keys);
    }

    [Theory]
    [InlineData("set", "postEdit")]
    [InlineData("set", "postEdit", "yes")]
    [InlineData("toggle", "postEdit", "on")]
    public async Task WrongCommandPrintsTheUsage(params string[] words)
    {
        var flags = new InMemoryFeatureFlags();
        using var error = new StringWriter();

        var exit = await FeatureFlagCommand.RunAsync(flags, words, TextWriter.Null, error, Ct);

        Assert.Equal(2, exit);
        Assert.Contains(FeatureFlagCommand.Usage, error.ToString(), StringComparison.Ordinal);
        Assert.All(flags.Values.Values, Assert.False);
    }

    [Fact]
    public void CatalogNamesAreUniqueCamelCaseAndFitTheColumn()
    {
        var names = FeatureFlagCatalog.All.Select(f => f.Name).ToList();
        Assert.Equal(names.Count, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(names, n => Assert.Matches("^[a-z][A-Za-z0-9]{0,63}$", n));
    }
}
