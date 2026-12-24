using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Platform.Modules.Editor.Contracts;

namespace Platform.Modules.Editor.Blocks;

/// <summary>
/// Formulas in the line of a text (E05-26b, ADR-0151): <c>&lt;span data-formula=""&gt;LaTeX&lt;/span&gt;</c> in inline
/// HTML (<see cref="InlineHtml"/>). Only the source is kept, as text on one line; the site's server draws it on every
/// reading. The limits hold for a whole document, since every formula of a post is drawn in one answer.
/// </summary>
public static partial class InlineFormulas
{
    /// <summary>The longest source of one formula in the line, in characters; a longer one is a «Формула» block.</summary>
    public const int MaxLength = 500;

    /// <summary>The most formulas in the lines of one document.</summary>
    public const int MaxCount = 200;

    /// <summary>The longest all the sources of a document are together, in characters.</summary>
    public const int MaxTotalLength = 10_000;

    /// <summary>The sources in cleaned inline HTML, in reading order.</summary>
    public static IEnumerable<string> Sources(string cleanedHtml)
    {
        ArgumentNullException.ThrowIfNull(cleanedHtml);
        return Formula().Matches(cleanedHtml).Select(m => WebUtility.HtmlDecode(m.Groups[1].Value));
    }

    /// <summary>A source on one line: white space runs are one space, control characters go.</summary>
    internal static string Normalize(string source) =>
        string.Concat(Spaces().Replace(source, " ").Where(c => !char.IsControl(c))).Trim();

    /// <summary>Checks the limits on the canonical blocks of a document read without errors; the first one over is told.</summary>
    internal static void Check(BlockSchemaSet schemas, JsonArray blocks, ICollection<BlockDocumentError> errors)
    {
        var count = 0;
        var total = 0;
        for (var index = 0; index < blocks.Count; index++)
        {
            if (blocks[index] is not JsonObject block || block["data"] is not JsonObject data
                || !schemas.Blocks.TryGetValue(block["type"]!.GetValue<string>(), out var schema))
            {
                continue;
            }

            foreach (var (field, at, html) in schema.Fields
                .Where(field => data[field.Name] is not null)
                .SelectMany(field => field.InlineTexts(data[field.Name]).Select(text => (field.Name, text.Path, text.Html))))
            {
                foreach (var source in Sources(html))
                {
                    count++;
                    total += source.Length;
                    var problem = source.Length > MaxLength
                        ? $"A formula in the text must be at most {MaxLength} characters long."
                        : count > MaxCount || total > MaxTotalLength
                            ? $"The text of a document holds at most {MaxCount} formulas, {MaxTotalLength} characters together."
                            : null;
                    if (problem is not null)
                    {
                        errors.Add(new($"blocks[{index}].data.{field}{at}", problem));
                        return;
                    }
                }
            }
        }
    }

    // The formula exactly as InlineHtml writes it: an empty attribute and the escaped source.
    [GeneratedRegex("<span data-formula=\"\">([^<]*)</span>", RegexOptions.CultureInvariant)]
    private static partial Regex Formula();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Spaces();
}
