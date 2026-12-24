using System.Text.Json.Nodes;
using Platform.Modules.Editor.Contracts;

namespace Platform.Modules.Editor.Blocks;

/// <summary>
/// The limits of the «Формула» blocks of a whole document (E05-26c, ADR-0151), as <see cref="InlineFormulas"/> has them
/// for formulas in the line: the site's server draws every formula of a post in one answer.
/// </summary>
public static class FormulaBlocks
{
    /// <summary>The most formula blocks of one document.</summary>
    public const int MaxCount = 200;

    /// <summary>The longest all their sources are together, in characters.</summary>
    public const int MaxTotalLength = 20_000;

    /// <summary>Checks the limits on the canonical blocks of a document read without errors; the first one over is told.</summary>
    internal static void Check(JsonArray blocks, ICollection<BlockDocumentError> errors)
    {
        var count = 0;
        var total = 0;
        for (var index = 0; index < blocks.Count; index++)
        {
            if (blocks[index] is not JsonObject block || block["type"]?.GetValue<string>() != BlockSchemas.Formula
                || block["data"]?["latex"] is not JsonValue latex)
            {
                continue;
            }

            count++;
            total += latex.GetValue<string>().Length;
            if (count > MaxCount || total > MaxTotalLength)
            {
                errors.Add(new(
                    $"blocks[{index}].data.latex",
                    $"В посте — до {MaxCount} блоков «Формула», вместе до {MaxTotalLength} символов."));
                return;
            }
        }
    }
}
