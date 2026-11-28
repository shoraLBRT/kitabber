namespace Platform.Modules.FeatureFlags;

/// <summary>
/// The operator's command for the flags (ADR-0125), run by the migrator on a stand: <c>flags</c> lists every flag
/// with its value, <c>flags set &lt;name&gt; on|off</c> changes one. The API reads the new value on its next request:
/// no deploy and no restart.
/// </summary>
public static class FeatureFlagCommand
{
    public const string Usage = "usage: flags | flags set <name> on|off";

    /// <param name="flags">Where the flags are kept.</param>
    /// <param name="words">The words after <c>flags</c>.</param>
    /// <param name="output">The list and the confirmation.</param>
    /// <param name="error">A wrong command or an unknown flag.</param>
    /// <param name="cancellationToken">Stops the command.</param>
    /// <returns>The exit code: 0 done, 2 a wrong command or an unknown flag.</returns>
    public static async Task<int> RunAsync(
        IFeatureFlags flags,
        IReadOnlyList<string> words,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(flags);
        ArgumentNullException.ThrowIfNull(words);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        switch (words)
        {
            case []:
                var values = await flags.GetAllAsync(cancellationToken);
                foreach (var flag in FeatureFlagCatalog.All)
                {
                    await output.WriteLineAsync($"{flag.Name}: {OnOff(values[flag.Name])} ({flag.Description})");
                }

                return 0;
            case ["set", var name, "on" or "off"]:
                var value = words[2];
                if (!await flags.SetAsync(name, value == "on", cancellationToken))
                {
                    var known = string.Join(", ", FeatureFlagCatalog.All.Select(f => f.Name));
                    await error.WriteLineAsync($"Unknown flag '{name}'. Known: {known}");
                    return 2;
                }

                await output.WriteLineAsync($"{name}: {value}");
                return 0;
            default:
                await error.WriteLineAsync(Usage);
                return 2;
        }
    }

    private static string OnOff(bool enabled) => enabled ? "on" : "off";
}
