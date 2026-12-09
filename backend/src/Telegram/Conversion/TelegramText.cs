using System.Text;
using Platform.Telegram.Contracts;

namespace Platform.Telegram.Conversion;

/// <summary>
/// The text of a message with its markup (ADR-0239): offsets in UTF-16 units, as in a .NET string. Markup that runs past
/// the text or has no length is dropped, so a broken entity costs its formatting and never the text.
/// </summary>
internal sealed class TelegramText
{
    private readonly List<Span> _spans;

    public TelegramText(string text, IEnumerable<TelegramTextEntity> entities)
    {
        Value = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        _spans = [];
        var index = 0;
        foreach (var entity in entities)
        {
            // A CRLF turned into LF would shift every offset after it: then the markup cannot be trusted.
            if (Value.Length != text.Length)
            {
                break;
            }

            if (entity.Offset >= 0 && entity.Length > 0 && entity.Offset + entity.Length <= Value.Length)
            {
                _spans.Add(new Span(entity, entity.Offset, entity.Offset + entity.Length, index++));
            }
        }
    }

    public string Value { get; }

    /// <summary>The block markup — code and quotes — from <paramref name="start"/> on, outermost first, without overlaps.</summary>
    public IEnumerable<Span> BlockSpans(int start)
    {
        var end = start;
        foreach (var span in _spans.Where(s => IsBlock(s.Entity.Type))
                     .OrderBy(s => s.Start).ThenByDescending(s => s.End).ThenBy(s => s.Index))
        {
            if (span.End <= end)
            {
                continue;
            }

            var clipped = span with { Start = Math.Max(span.Start, end) };
            end = clipped.End;
            yield return clipped;
        }
    }

    /// <summary>Whether every character of <c>[start, end)</c> that is not white space is bold.</summary>
    public bool IsBold(int start, int end)
    {
        for (var i = start; i < end; i++)
        {
            if (!char.IsWhiteSpace(Value[i]) && !_spans.Any(s => s.Entity.Type == "bold" && s.Start <= i && i < s.End))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Whether markup of a block — code or quote — touches <c>[start, end)</c>.</summary>
    public bool HasBlockIn(int start, int end) =>
        _spans.Any(s => IsBlock(s.Entity.Type) && s.Start < end && s.End > start);

    /// <summary>Whether a part of <c>[start, end)</c> is hidden as a spoiler.</summary>
    public bool HasSpoilerIn(int start, int end) =>
        _spans.Any(s => s.Entity.Type == "spoiler" && s.Start < end && s.End > start);

    /// <summary><c>[start, end)</c> without white space at either end; empty when nothing else is there.</summary>
    public (int Start, int End) Trim(int start, int end)
    {
        while (start < end && char.IsWhiteSpace(Value[start]))
        {
            start++;
        }

        while (end > start && char.IsWhiteSpace(Value[end - 1]))
        {
            end--;
        }

        return (start, end);
    }

    /// <summary>
    /// <c>[start, end)</c> as the inline HTML of a text block: bold, italic and links, line breaks as <c>&lt;br&gt;</c>.
    /// The rest of the markup — underline, strikethrough, inline code, hashtags — has no tag in the editor and leaves
    /// its text as it is.
    /// </summary>
    public string Html(int start, int end)
    {
        var inline = _spans.Where(s => s.Start < end && s.End > start && Tag(s) is not null)
            .Select(s => s with { Start = Math.Max(s.Start, start), End = Math.Min(s.End, end) })
            .ToList();
        var cuts = new SortedSet<int>(inline.SelectMany(s => new[] { s.Start, s.End })) { start, end };
        var open = new List<Span>();
        var html = new StringBuilder();
        var from = start;
        foreach (var to in cuts.Where(c => c > start))
        {
            // The markup over this run, outer first; a link inside a link is not a link.
            var active = new List<Span>();
            var inLink = false;
            foreach (var span in inline.Where(s => s.Start <= from && s.End >= to)
                         .OrderBy(s => s.Start).ThenByDescending(s => s.End).ThenBy(s => s.Index))
            {
                var isLink = Tag(span) == "a";
                if (isLink && inLink)
                {
                    continue;
                }

                inLink |= isLink;
                active.Add(span);
            }

            var common = 0;
            while (common < open.Count && common < active.Count && open[common].Index == active[common].Index)
            {
                common++;
            }

            for (var i = open.Count - 1; i >= common; i--)
            {
                html.Append("</").Append(Tag(open[i])).Append('>');
            }

            open.RemoveRange(common, open.Count - common);
            foreach (var span in active.Skip(common))
            {
                html.Append(OpeningTag(span));
                open.Add(span);
            }

            AppendText(html, Value.AsSpan(from, to - from));
            from = to;
        }

        for (var i = open.Count - 1; i >= 0; i--)
        {
            html.Append("</").Append(Tag(open[i])).Append('>');
        }

        return html.ToString();
    }

    private static bool IsBlock(string type) => type is "pre" or "blockquote" or "expandable_blockquote";

    private static string? Tag(Span span) => span.Entity.Type switch
    {
        "bold" => "b",
        "italic" => "i",
        "text_link" or "url" or "email" or "mention" => "a",
        _ => null,
    };

    private string OpeningTag(Span span)
    {
        if (Tag(span) != "a")
        {
            return $"<{Tag(span)}>";
        }

        // The whole entity names the address, even where only a part of it falls into this block.
        var text = Value.Substring(span.Entity.Offset, span.Entity.Length).Trim();
        var href = span.Entity.Type switch
        {
            "text_link" => span.Entity.Url ?? string.Empty,
            "email" => "mailto:" + text,
            "mention" => "https://t.me/" + text.TrimStart('@'),
            _ => text.Contains("://", StringComparison.Ordinal) ? text : "https://" + text,
        };
        var attribute = new StringBuilder();
        AppendText(attribute, href);
        return $"<a href=\"{attribute}\">";
    }

    private static void AppendText(StringBuilder html, ReadOnlySpan<char> text)
    {
        foreach (var c in text)
        {
            html.Append(c switch
            {
                '&' => "&amp;",
                '<' => "&lt;",
                '>' => "&gt;",
                '"' => "&quot;",
                '\n' => "<br>",
                _ => c.ToString(),
            });
        }
    }

    /// <param name="Entity">The markup as Telegram gave it.</param>
    /// <param name="Start">Where it starts in this text, maybe clipped to a block.</param>
    /// <param name="End">Where it ends.</param>
    /// <param name="Index">Its place among the markup: ties of nesting keep Telegram's order.</param>
    internal sealed record Span(TelegramTextEntity Entity, int Start, int End, int Index);
}
