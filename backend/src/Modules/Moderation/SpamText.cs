using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Platform.Modules.Moderation;

/// <summary>
/// The matching of the antispam (E15-08, ADR-0172), without a database. The text and the entries of the lists are
/// normalized by one function (<see cref="Normalize"/>): lower case, <c>ё</c>→<c>е</c>, Latin letters and digits that
/// look like Cyrillic ones read as Cyrillic, and a run of one character as one. A stop entry matches words in a row; an
/// entry ending with <c>*</c> matches the start of its last word. Morphology and words broken by separators are the
/// vocabulary filter's (<see cref="Lexicon"/>, ADR-0173). A domain matches itself and every subdomain, in links and in the text without a scheme.
/// </summary>
public static partial class SpamText
{
    /// <summary>The longest value of an entry of a list.</summary>
    public const int EntryMaxLength = 200;

    /// <summary>The link shorteners known without an entry: their links hide where they lead.</summary>
    public static IReadOnlyList<string> BuiltInShorteners { get; } =
    [
        "bit.ly", "bitly.com", "tinyurl.com", "clck.ru", "vk.cc", "cutt.ly", "is.gd", "v.gd", "goo.gl", "ow.ly",
        "rebrand.ly", "shorturl.at", "tiny.cc", "rb.gy", "u.to", "goo.su", "t.ly", "lnkd.in",
    ];

    private static readonly IdnMapping _idn = new();

    /// <summary>The text normalized: what the stop entries and the fingerprints are matched against.</summary>
    public static string Normalize(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var result = new StringBuilder(text.Length);
        foreach (var raw in text)
        {
            var c = Lookalike(char.ToLowerInvariant(raw));
            if (result.Length == 0 || result[^1] != c)
            {
                result.Append(c);
            }
        }

        return result.ToString();
    }

    /// <summary>The words of the normalized text: runs of letters and digits.</summary>
    public static IReadOnlyList<string> Words(string text) =>
        [.. WordPattern().Matches(Normalize(text)).Select(m => m.Value)];

    /// <summary>
    /// The value a stop entry is kept and matched by: its words joined by a space, with a final <c>*</c> kept; <c>null</c>
    /// when it has no word.
    /// </summary>
    public static string? NormalizeEntry(string list, string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (SpamLists.IsLexicon(list))
        {
            return Lexicon.Pattern(value)?.ToString();
        }

        if (list != SpamLists.StopWord)
        {
            return NormalizeDomain(value);
        }

        var trimmed = value.Trim();
        var prefix = trimmed.EndsWith('*');
        var words = Words(prefix ? trimmed.TrimEnd('*') : trimmed);
        return words.Count == 0 ? null : string.Join(' ', words) + (prefix ? "*" : string.Empty);
    }

    /// <summary>
    /// The host of a domain or a link as the lists keep it: lower case, international names in punycode, without a
    /// scheme, a path, a port or a leading <c>www.</c>; <c>null</c> when it is not a domain.
    /// </summary>
    public static string? NormalizeDomain(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var host = value.Trim().ToLowerInvariant();
        var scheme = host.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0)
        {
            host = host[(scheme + 3)..];
        }

        var end = host.IndexOfAny(['/', '?', '#', ':']);
        if (end >= 0)
        {
            host = host[..end];
        }

        if (host.LastIndexOf('@') is var at and >= 0)
        {
            host = host[(at + 1)..];
        }

        host = host.Trim('.');
        if (host.StartsWith("www.", StringComparison.Ordinal))
        {
            host = host[4..];
        }

        if (!host.Contains('.', StringComparison.Ordinal) || host.Length > 253)
        {
            return null;
        }

        try
        {
            host = _idn.GetAscii(host);
        }
        catch (ArgumentException)
        {
            return null;
        }

        return AsciiHostPattern().IsMatch(host) ? host : null;
    }

    /// <summary>The hosts the content names: those of its links and the domains written in its text.</summary>
    public static IReadOnlySet<string> Hosts(string text, IEnumerable<string> links)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(links);
        var hosts = new HashSet<string>(StringComparer.Ordinal);
        foreach (var link in links.Concat(DomainPattern().Matches(text).Select(m => m.Value)))
        {
            if (NormalizeDomain(link) is { } host)
            {
                hosts.Add(host);
            }
        }

        return hosts;
    }

    /// <summary>Whether <paramref name="host"/> is <paramref name="domain"/> or one of its subdomains.</summary>
    public static bool IsWithin(string host, string domain)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(domain);
        return host == domain
            || (host.Length > domain.Length && host.EndsWith(domain, StringComparison.Ordinal)
                && host[host.Length - domain.Length - 1] == '.');
    }

    /// <summary>Whether the stop entry (<see cref="NormalizeEntry"/>) is in the words of the text, in a row.</summary>
    public static bool Contains(IReadOnlyList<string> words, string entry)
    {
        ArgumentNullException.ThrowIfNull(words);
        ArgumentNullException.ThrowIfNull(entry);
        var prefix = entry.EndsWith('*');
        var wanted = (prefix ? entry[..^1] : entry).Split(' ');
        for (var i = 0; i + wanted.Length <= words.Count; i++)
        {
            var all = true;
            for (var j = 0; j < wanted.Length && all; j++)
            {
                all = prefix && j == wanted.Length - 1
                    ? words[i + j].StartsWith(wanted[j], StringComparison.Ordinal)
                    : words[i + j] == wanted[j];
            }

            if (all)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// What the vocabulary filter (ADR-0173) finds in the text: the patterns of the obscene words and of the insults, the
    /// built-in ones and the admin's, each with its list; a word an exception fits is skipped.
    /// </summary>
    public static IReadOnlyList<(string List, string Value)> LexiconMatches(SpamListSnapshot snapshot, string text)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var words = Lexicon.Words(text);
        if (words.Count == 0)
        {
            return [];
        }

        var builtIn = LexiconSet.BuiltIn;
        var allowed = builtIn.Allowed.Concat(Patterns(snapshot, SpamLists.ProfanityAllow)).ToList();
        return
        [
            .. Lexicon.Matches(words, builtIn.Obscene.Concat(Patterns(snapshot, SpamLists.Profanity)), allowed)
                .Select(p => (SpamLists.Profanity, p.ToString())),
            .. Lexicon.Matches(words, builtIn.Insults.Concat(Patterns(snapshot, SpamLists.Insult)), allowed)
                .Select(p => (SpamLists.Insult, p.ToString())),
        ];
    }

    /// <summary>What of the lists the words and the hosts of a content match, each with its list.</summary>
    public static IReadOnlyList<(string List, string Value)> Matches(
        SpamListSnapshot snapshot, IReadOnlyList<string> words, IReadOnlySet<string> hosts)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(hosts);
        var matched = new List<(string, string)>();
        matched.AddRange(snapshot.Of(SpamLists.StopWord).Where(entry => Contains(words, entry))
            .Select(entry => (SpamLists.StopWord, entry)));
        foreach (var host in hosts)
        {
            if (snapshot.Of(SpamLists.SpamDomain).FirstOrDefault(d => IsWithin(host, d)) is { } spam)
            {
                matched.Add((SpamLists.SpamDomain, spam));
            }

            if (BuiltInShorteners.Concat(snapshot.Of(SpamLists.Shortener)).FirstOrDefault(d => IsWithin(host, d))
                is { } shortener)
            {
                matched.Add((SpamLists.Shortener, shortener));
            }
        }

        return matched;
    }

    /// <summary>
    /// The fingerprint of the words of a text: the SHA-256 of them joined by a space, in hex, and the length of that
    /// joined text (short texts are not checked for repeats).
    /// </summary>
    public static (string Hash, int Length) Fingerprint(IReadOnlyList<string> words)
    {
        ArgumentNullException.ThrowIfNull(words);
        var joined = string.Join(' ', words);
        return (Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(joined))), joined.Length);
    }

    private static IEnumerable<LexiconPattern> Patterns(SpamListSnapshot snapshot, string list) =>
        snapshot.Of(list).Select(Lexicon.Pattern).OfType<LexiconPattern>();

    // The Latin letters and digits that are written for the Cyrillic ones they look like, and ё.
    private static char Lookalike(char c) => c switch
    {
        'ё' => 'е',
        'a' => 'а',
        'c' => 'с',
        'e' => 'е',
        'o' => 'о',
        'p' => 'р',
        'x' => 'х',
        'y' => 'у',
        'k' => 'к',
        'm' => 'м',
        't' => 'т',
        '0' => 'о',
        '3' => 'з',
        _ => c,
    };

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex WordPattern();

    // A domain in the text, with or without a scheme: labels of letters, digits and hyphens, a top level of letters.
    [GeneratedRegex(@"(?:https?://)?(?:[\p{L}\p{N}](?:[\p{L}\p{N}-]{0,61}[\p{L}\p{N}])?\.)+[\p{L}](?:[\p{L}\p{N}-]{0,61}[\p{L}\p{N}])?", RegexOptions.IgnoreCase)]
    private static partial Regex DomainPattern();

    [GeneratedRegex(@"^(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z](?:[a-z0-9-]{0,61}[a-z0-9])?$")]
    private static partial Regex AsciiHostPattern();
}
