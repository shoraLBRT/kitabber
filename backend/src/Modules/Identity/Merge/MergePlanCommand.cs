using System.Text.Json;
using System.Text.Json.Serialization;

namespace Platform.Modules.Identity.Merge;

/// <summary>
/// The operator's dry run of the merge (E18-06, ADR-0269), run by the migrator on a stand:
/// <c>merge-plan &lt;export.json&gt; [&lt;report.json&gt;]</c> reads an export of another project's accounts and writes the
/// report — to the second file, or to the output. It changes nothing in the database.
/// </summary>
public static class MergePlanCommand
{
    public const string Usage = "usage: merge-plan <export.json> [<report.json>]";

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <returns>The exit code: 0 the report is written (conflicts included), 2 a wrong command or export.</returns>
    public static async Task<int> RunAsync(
        AccountMergePlanner planner,
        IReadOnlyList<string> words,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(planner);
        ArgumentNullException.ThrowIfNull(words);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        if (words is not ([_] or [_, _]))
        {
            await error.WriteLineAsync(Usage);
            return 2;
        }

        AccountExport? export;
        try
        {
            await using var file = File.OpenRead(words[0]);
            export = await JsonSerializer.DeserializeAsync<AccountExport>(file, _json, cancellationToken);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            await error.WriteLineAsync($"Cannot read the export '{words[0]}': {e.Message}");
            return 2;
        }

        if (AccountMergePlanner.Validate(export) is { } invalid)
        {
            await error.WriteLineAsync(invalid);
            return 2;
        }

        var report = await planner.PlanAsync(export!, cancellationToken);
        var text = JsonSerializer.Serialize(report, _json);
        if (words is [_, var target])
        {
            await File.WriteAllTextAsync(target, text + "\n", cancellationToken);
        }
        else
        {
            await output.WriteLineAsync(text);
        }

        var s = report.Summary;
        await error.WriteLineAsync(
            $"accounts {s.Accounts}: new {s.New}, match {s.Matched}, conflict {s.Conflicts}, rejected {s.Rejected}");
        return 0;
    }
}
