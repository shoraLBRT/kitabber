using System.Net;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using Ganss.Xss;

namespace Platform.Modules.Editor.Blocks;

/// <summary>
/// Cleans the inline HTML of a text field by an allow list (ADR-0023): the formatting the editor offers — bold, italic,
/// marker, link — and line breaks. Any other element is unwrapped and keeps its text; scripts, styles and the like go
/// with their content. Links keep only <c>href</c> with an <c>http</c>, <c>https</c> or <c>mailto</c> address and
/// get <c>rel="nofollow ugc noopener noreferrer"</c>. A mention (E05-21, ADR-0148) is
/// <c>&lt;a data-mention="&lt;blog id&gt;"&gt;&lt;/a&gt;</c>: only the blog's id is kept — no address, no text — and the
/// reader's page draws the blog's current name from the id; a <c>data-mention</c> that is not an id is dropped and the
/// link stays an ordinary one. A footnote marker (E05-27, ADR-0152) is
/// <c>&lt;sup data-footnote="&lt;footnote id&gt;"&gt;&lt;/sup&gt;</c>: only the id is kept, the reader's page draws its
/// number from the order of the markers; a <c>sup</c> without an id is unwrapped. A formula in the line
/// (E05-26b, ADR-0151) is <c>&lt;span data-formula=""&gt;LaTeX&lt;/span&gt;</c>: the source alone, as text
/// (<see cref="InlineFormulas"/>); any other <c>span</c> is unwrapped. Safe to share between threads.
/// </summary>
public sealed partial class InlineHtml
{
    /// <summary>The <c>rel</c> every link gets: user content is not endorsed and does not reach the opener.</summary>
    public const string LinkRel = "nofollow ugc noopener noreferrer";

    /// <summary>The attribute of a mention: the id of the blog mentioned (ADR-0148).</summary>
    public const string MentionAttribute = "data-mention";

    /// <summary>The attribute of a footnote marker: the id of its entry in the footnotes block (ADR-0152).</summary>
    public const string FootnoteAttribute = "data-footnote";

    /// <summary>The attribute that makes a <c>span</c> a formula in the line; it is always empty (ADR-0151).</summary>
    public const string FormulaAttribute = "data-formula";

    /// <summary>The elements a text field may hold.</summary>
    public static readonly IReadOnlySet<string> AllowedTags =
        new HashSet<string>(["b", "strong", "i", "em", "mark", "a", "br", "sup", "span"], StringComparer.OrdinalIgnoreCase);

    /// <summary>The address schemes a link may have.</summary>
    public static readonly IReadOnlySet<string> AllowedSchemes =
        new HashSet<string>(["http", "https", "mailto"], StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> _droppedWithContent = new(
        ["script", "style", "template", "noscript", "noembed", "noframes", "iframe", "frameset", "object", "embed",
            "svg", "math", "textarea", "select", "option", "title", "head", "xmp", "plaintext"],
        StringComparer.OrdinalIgnoreCase);

    private readonly HtmlSanitizer _sanitizer;

    public InlineHtml()
    {
        _sanitizer = new HtmlSanitizer(new HtmlSanitizerOptions
        {
            AllowedTags = new HashSet<string>(AllowedTags, StringComparer.OrdinalIgnoreCase),
            AllowedAttributes = new HashSet<string>(
                ["href", MentionAttribute, FootnoteAttribute, FormulaAttribute], StringComparer.OrdinalIgnoreCase),
            AllowedSchemes = new HashSet<string>(AllowedSchemes, StringComparer.OrdinalIgnoreCase),
            UriAttributes = new HashSet<string>(["href"], StringComparer.OrdinalIgnoreCase),
            // No style attribute or element is allowed, so no CSS property is either.
            AllowedCssProperties = new HashSet<string>(StringComparer.Ordinal),
        })
        {
            KeepChildNodes = true,
        };
        // Unwrapping keeps the text of an unknown element; these go with everything inside them.
        _sanitizer.RemovingTag += (_, e) =>
        {
            if (_droppedWithContent.Contains(e.Tag.LocalName))
            {
                while (e.Tag.FirstChild is { } child)
                {
                    e.Tag.RemoveChild(child);
                }
            }
        };
        _sanitizer.PostProcessNode += (_, e) =>
        {
            if (e.Node is IElement { LocalName: "span" } span)
            {
                CleanFormula(span, e.ReplacementNodes);
                return;
            }

            (e.Node as IElement)?.RemoveAttribute(FormulaAttribute);

            if (e.Node is IElement { LocalName: "sup" } sup)
            {
                CleanFootnote(sup, e.ReplacementNodes);
                return;
            }

            if (e.Node is not IElement { LocalName: "a" } link)
            {
                return;
            }

            link.RemoveAttribute(FootnoteAttribute);

            if (link.GetAttribute(MentionAttribute) is { } mention)
            {
                if (Guid.TryParse(mention, out var blogId))
                {
                    // A mention is the id alone: the text the client sent is never shown (ADR-0148).
                    link.RemoveAttribute("href");
                    link.RemoveAttribute("rel");
                    link.SetAttribute(MentionAttribute, blogId.ToString("D"));
                    link.TextContent = string.Empty;
                    return;
                }

                link.RemoveAttribute(MentionAttribute);
                if (!link.HasAttribute("href"))
                {
                    // Not a mention and not a link: only its text is left.
                    foreach (var child in link.ChildNodes.ToList())
                    {
                        e.ReplacementNodes.Add(child);
                    }

                    return;
                }
            }

            link.SetAttribute("rel", LinkRel);
        };
    }

    // A footnote marker is the id alone (ADR-0152): no text, no other attribute. A sup that is not a marker is not
    // formatting the editor offers, so only its text is left.
    private static void CleanFootnote(IElement sup, ICollection<INode> replacement)
    {
        sup.RemoveAttribute(MentionAttribute);
        if (sup.GetAttribute(FootnoteAttribute) is { } value && Guid.TryParse(value, out var id) && id != Guid.Empty)
        {
            sup.SetAttribute(FootnoteAttribute, id.ToString("D"));
            sup.TextContent = string.Empty;
            return;
        }

        Unwrap(sup, replacement);
    }

    // A formula is its source alone, as text (ADR-0151): markup inside goes, the attribute is empty. A span that is not
    // a formula, or a formula without a source, leaves only what is in it.
    private static void CleanFormula(IElement span, ICollection<INode> replacement)
    {
        if (span.HasAttribute(FormulaAttribute) && InlineFormulas.Normalize(span.TextContent) is { Length: > 0 } source)
        {
            span.RemoveAttribute("href");
            span.RemoveAttribute(MentionAttribute);
            span.RemoveAttribute(FootnoteAttribute);
            span.SetAttribute(FormulaAttribute, string.Empty);
            span.TextContent = source;
            return;
        }

        Unwrap(span, replacement);
    }

    private static void Unwrap(IElement element, ICollection<INode> replacement)
    {
        foreach (var child in element.ChildNodes.ToList())
        {
            replacement.Add(child);
        }

        if (replacement.Count == 0)
        {
            replacement.Add(element.Owner!.CreateTextNode(string.Empty));
        }
    }

    /// <summary>Returns <paramref name="html"/> with everything outside the allow list removed.</summary>
    public string Clean(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        return _sanitizer.Sanitize(html);
    }

    /// <summary>
    /// Whether cleaned inline HTML shows any text: without the tags and with entities decoded, something other than
    /// white space, no-break and zero-width spaces is left (the "empty post" check of publishing, ADR-0046).
    /// </summary>
    public static bool HasText(string cleanedHtml)
    {
        ArgumentNullException.ThrowIfNull(cleanedHtml);
        if (Mention().IsMatch(cleanedHtml))
        {
            // A mention has no stored text, but the reader sees the blog's name in its place (ADR-0148).
            return true;
        }

        var text = WebUtility.HtmlDecode(Tag().Replace(cleanedHtml, " "));
        return text.Any(c => !char.IsWhiteSpace(c) && c != ' ' && c != '​' && c != '﻿');
    }

    /// <summary>
    /// The number of characters a reader sees in cleaned inline HTML: without the tags, with entities decoded and a
    /// line break as one character (the caption limit of an image, ADR-0049).
    /// </summary>
    public static int TextLength(string cleanedHtml)
    {
        ArgumentNullException.ThrowIfNull(cleanedHtml);
        return WebUtility.HtmlDecode(Tag().Replace(Break().Replace(cleanedHtml, "\n"), string.Empty)).Length;
    }

    [GeneratedRegex(@"<br\s*/?>", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Break();

    [GeneratedRegex("<[^>]*>", RegexOptions.CultureInvariant)]
    private static partial Regex Tag();

    [GeneratedRegex("<a data-mention=\"", RegexOptions.CultureInvariant)]
    private static partial Regex Mention();
}
