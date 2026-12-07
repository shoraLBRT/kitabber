using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;

namespace Platform.Mail;

/// <summary>A letter ready to send.</summary>
public sealed record RenderedEmail(string Subject, string Text, string Html);

/// <summary>
/// Renders a template (ADR-0017). A template is three files in <c>Templates/&lt;culture&gt;/</c>:
/// <c>&lt;name&gt;.subject.txt</c>, <c>&lt;name&gt;.txt</c> and <c>&lt;name&gt;.html</c>; the text and the HTML are put
/// into that culture's <c>_layout.txt</c> and <c>_layout.html</c> at <c>{{content}}</c>. Placeholders are
/// <c>{{name}}</c>; values are escaped in HTML. Built in: <c>{{product}}</c>, <c>{{subject}}</c> and
/// <c>{{color.&lt;role&gt;}}</c> (the light palette of the brand). A placeholder without a value is an error, so a
/// letter never goes out with a hole in it. <c>{{#rows}}…{{/rows}}</c> repeats its inside for every row of the list
/// <c>rows</c> (ADR-0213): a placeholder there is the row's value, else the letter's; an empty list leaves nothing, so a
/// list of one row is also the only condition. Lists do not nest. Values are put in once and never read as a template.
/// </summary>
public sealed partial class MailTemplateRenderer(IMailTemplateSource source, MailBrand brand)
{
    /// <summary>The language of the product: every template exists in it, other cultures fall back to it.</summary>
    public const string DefaultCulture = "ru";

    private const string _content = "content";
    private const string _subject = "subject";
    private const string _product = "product";
    private const string _colorPrefix = "color.";

    private static readonly Dictionary<string, IReadOnlyList<IReadOnlyDictionary<string, string>>> _noLists = [];

    /// <param name="template">The template's name.</param>
    /// <param name="culture">The recipient's language.</param>
    /// <param name="values">The placeholders; text, escaped in HTML.</param>
    /// <param name="lists">The rows of the template's lists, by the list's name; escaped like the values.</param>
    public RenderedEmail Render(
        string template,
        CultureInfo culture,
        IReadOnlyDictionary<string, string> values,
        IReadOnlyDictionary<string, IReadOnlyList<IReadOnlyDictionary<string, string>>>? lists = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(template);
        ArgumentNullException.ThrowIfNull(culture);
        ArgumentNullException.ThrowIfNull(values);
        lists ??= _noLists;
        var reserved = values.Keys.Concat(lists.Values.SelectMany(rows => rows).SelectMany(row => row.Keys))
            .Where(IsBuiltIn).Distinct().ToList();
        if (reserved.Count > 0)
        {
            throw new ArgumentException(
                $"values may not set the built-in placeholders {string.Join(", ", reserved)}", nameof(values));
        }

        var language = ResolveCulture(template, culture);
        string File(string name) => source.Find(language, name)
            ?? throw new InvalidOperationException($"mail template {language}/{name} is missing");

        string? Value(string key) => key == _product ? brand.ProductName
            : key.StartsWith(_colorPrefix, StringComparison.Ordinal)
                ? brand.Colors.GetValueOrDefault(key[_colorPrefix.Length..])
                : values.GetValueOrDefault(key);

        var subjectFile = $"{template}.subject.txt";
        var subject = Fill(subjectFile, File(subjectFile), Value, html: false, lists).Trim();
        string? WithSubject(string key) => key == _subject ? subject : Value(key);

        var text = Fill($"{template}.txt", File($"{template}.txt"), WithSubject, html: false, lists).Trim();
        var html = Fill($"{template}.html", File($"{template}.html"), WithSubject, html: true, lists).Trim();
        var textLayout = Fill("_layout.txt", File("_layout.txt"), k => k == _content ? text : WithSubject(k), html: false, lists);
        var htmlLayout = Fill("_layout.html", File("_layout.html"), k => k == _content ? html : WithSubject(k), html: true, lists);
        return new RenderedEmail(subject, textLayout.Trim() + "\n", htmlLayout.Trim() + "\n");
    }

    /// <summary>The culture whose template is used: <paramref name="culture"/>, its parents, then <see cref="DefaultCulture"/>.</summary>
    public string ResolveCulture(string template, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);
        for (var c = culture; !string.IsNullOrEmpty(c.Name); c = c.Parent)
        {
            if (source.Find(c.Name, $"{template}.subject.txt") is not null)
            {
                return c.Name;
            }
        }

        return source.Find(DefaultCulture, $"{template}.subject.txt") is not null
            ? DefaultCulture
            : throw new ArgumentException($"there is no mail template '{template}'", nameof(template));
    }

    private static bool IsBuiltIn(string key) =>
        key is _content or _subject or _product || key.StartsWith(_colorPrefix, StringComparison.Ordinal);

    // {{content}} is the already rendered body: it is inserted as is, every other value is escaped in HTML. One pass over
    // the template: a value that looks like a placeholder stays text.
    private static string Fill(
        string file,
        string text,
        Func<string, string?> value,
        bool html,
        IReadOnlyDictionary<string, IReadOnlyList<IReadOnlyDictionary<string, string>>> lists)
    {
        var missing = new SortedSet<string>(StringComparer.Ordinal);
        var result = ListOrPlaceholder().Replace(text, m =>
        {
            if (!m.Groups["list"].Success)
            {
                return One(m, value);
            }

            if (!lists.TryGetValue(m.Groups["list"].Value, out var rows))
            {
                missing.Add("#" + m.Groups["list"].Value);
                return m.Value;
            }

            return string.Concat(rows.Select(row => Placeholder().Replace(
                m.Groups["inside"].Value, inner => One(inner, key => row.GetValueOrDefault(key) ?? value(key)))));
        });
        return missing.Count == 0
            ? result
            : throw new ArgumentException(
                $"mail template {file} has no value for {string.Join(", ", missing.Select(k => "{{" + k + "}}"))}");

        string One(Match m, Func<string, string?> from)
        {
            var key = m.Groups["key"].Value;
            var v = from(key);
            if (v is null)
            {
                missing.Add(key);
                return m.Value;
            }

            return html && key != _content ? WebUtility.HtmlEncode(v) : v;
        }
    }

    [GeneratedRegex(@"\{\{\s*(?<key>[a-z][a-z0-9_.-]*)\s*\}\}", RegexOptions.CultureInvariant)]
    private static partial Regex Placeholder();

    [GeneratedRegex(
        @"\{\{#(?<list>[a-z][a-z0-9_-]*)\}\}\r?\n?(?<inside>.*?)\{\{/\k<list>\}\}\r?\n?|\{\{\s*(?<key>[a-z][a-z0-9_.-]*)\s*\}\}",
        RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex ListOrPlaceholder();
}
