using System.Text;
using System.Text.RegularExpressions;

namespace Platform.Modules.Moderation;

/// <summary>
/// A pattern of one word of the vocabulary filter (E15-18, ADR-0173), kept as text: <c>слово</c> is the whole word,
/// <c>корень*</c> its start, <c>*корень</c> its end and <c>*корень*</c> anywhere in it. The root is normalized by
/// <see cref="Lexicon.Normalize"/>.
/// </summary>
/// <param name="Root">The normalized letters.</param>
/// <param name="AnyBefore">Whether anything may come before the root.</param>
/// <param name="AnyAfter">Whether anything may come after the root.</param>
public sealed record LexiconPattern(string Root, bool AnyBefore, bool AnyAfter)
{
    /// <summary>The pattern as it is kept and shown.</summary>
    public override string ToString() => (AnyBefore ? "*" : string.Empty) + Root + (AnyAfter ? "*" : string.Empty);
}

/// <summary>The built-in vocabulary of the filter, read once from the data files in <c>Lexicon/</c>.</summary>
/// <param name="Obscene">The obscene words (<c>obscene.txt</c>).</param>
/// <param name="Insults">The insults and rude words (<c>insult.txt</c>).</param>
/// <param name="Allowed">The exceptions (<c>allowed.txt</c>).</param>
public sealed record LexiconSet(
    IReadOnlyList<LexiconPattern> Obscene,
    IReadOnlyList<LexiconPattern> Insults,
    IReadOnlyList<LexiconPattern> Allowed)
{
    private static readonly Lazy<LexiconSet> _builtIn = new(() => new LexiconSet(
        Read("obscene.txt"), Read("insult.txt"), Read("allowed.txt")));

    /// <summary>The vocabulary shipped with the platform; the admin's entries add to it.</summary>
    public static LexiconSet BuiltIn => _builtIn.Value;

    /// <summary>The patterns of a data file: one a line, lines starting with <c>#</c> and empty ones skipped.</summary>
    public static IReadOnlyList<LexiconPattern> Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return [.. text.Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.Length > 0 && !line.StartsWith('#'))
            .Select(line => Lexicon.Pattern(line)
                ?? throw new InvalidOperationException($"'{line}' is not a pattern of the vocabulary filter."))];
    }

    private static IReadOnlyList<LexiconPattern> Read(string file)
    {
        var name = $"Platform.Modules.Moderation.Lexicon.{file}";
        using var stream = typeof(LexiconSet).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"The vocabulary file {name} is not embedded.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return Parse(reader.ReadToEnd());
    }
}

/// <summary>
/// The vocabulary filter (E15-18, ADR-0173): obscene words and insults matched by roots, word by word, with exceptions.
/// The text is normalized harder than for the stop words (<see cref="SpamText.Normalize"/>): besides lower case,
/// <c>ё</c>→<c>е</c>, Latin lookalikes and collapsed repeats, <c>@ $ 4 6</c> and <c>u n r</c> read as
/// <c>а с ч б</c> and <c>и п г</c>, an upper <c>B H</c> as <c>в н</c>. A <c>*</c> inside a word stands for one hidden
/// letter («х*й»), and letters written one by one («х у й», «х.у.й») are read as one word.
/// </summary>
public static partial class Lexicon
{
    /// <summary>How many letters written apart make a word: fewer are ordinary one-letter words («и в»).</summary>
    public const int SpelledOutMin = 3;

    /// <summary>The mark of a hidden letter inside a word.</summary>
    public const char Hidden = '*';

    /// <summary>The text normalized for the filter; a <c>*</c> is kept and never collapsed.</summary>
    public static string Normalize(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var result = new StringBuilder(text.Length);
        foreach (var raw in text)
        {
            var c = Lookalike(raw);
            if (result.Length == 0 || result[^1] != c || c == Hidden)
            {
                result.Append(c);
            }
        }

        return result.ToString();
    }

    /// <summary>
    /// The words of the text for the filter: runs of letters with hidden letters inside, and letters written one by one
    /// joined into one word.
    /// </summary>
    public static IReadOnlyList<string> Words(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var words = new List<string>();
        var spelled = new StringBuilder();
        var spelledCyrillic = false;
        var previousEnd = -1;
        // Words are cut from the text as written: letters, hidden letters and the signs read as letters. Only a word
        // with a Cyrillic letter is checked: a Latin or hex one («ebay», the id «e6ab…» of a mention) is not Russian.
        foreach (Match match in RawWordPattern().Matches(text))
        {
            var cyrillic = CyrillicPattern().IsMatch(match.Value);
            var word = Normalize(match.Value).Trim(Hidden);
            if (word.Length == 0)
            {
                continue;
            }

            // A single letter close to the one before («х у й», «х.у.й») goes on the word spelled out.
            if (word.Length == 1 && (spelled.Length == 0 || match.Index - previousEnd <= 2))
            {
                spelled.Append(word);
                spelledCyrillic |= cyrillic;
            }
            else
            {
                Flush(words, spelled, spelledCyrillic);
                spelledCyrillic = false;
                if (word.Length == 1)
                {
                    spelled.Append(word);
                    spelledCyrillic = cyrillic;
                }
                else if (cyrillic)
                {
                    words.Add(word);
                }
            }

            previousEnd = match.Index + match.Length;
        }

        Flush(words, spelled, spelledCyrillic);
        return words;
    }

    /// <summary>
    /// The pattern of an entry (<c>слово</c>, <c>корень*</c>, <c>*корень</c>, <c>*корень*</c>); <c>null</c> when it is
    /// not one word of letters, at least two, after normalization.
    /// </summary>
    public static LexiconPattern? Pattern(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var trimmed = value.Trim();
        var before = trimmed.StartsWith(Hidden);
        var after = trimmed.Length > 1 && trimmed.EndsWith(Hidden);
        var root = Normalize(trimmed.Trim(Hidden));
        return root.Length >= 2 && LettersPattern().IsMatch(root) ? new LexiconPattern(root, before, after) : null;
    }

    /// <summary>
    /// Whether <paramref name="word"/> fits the pattern. A hidden letter of the word stands for any one letter of the
    /// root, but no more than half of the root may be hidden; <paramref name="hiddenFits"/> <c>false</c> takes the word
    /// literally (an exception never lets a hidden word through).
    /// </summary>
    public static bool Fits(string word, LexiconPattern pattern, bool hiddenFits = true)
    {
        ArgumentNullException.ThrowIfNull(word);
        ArgumentNullException.ThrowIfNull(pattern);
        var root = pattern.Root;
        if (word.Length < root.Length || (!pattern.AnyBefore && !pattern.AnyAfter && word.Length != root.Length))
        {
            return false;
        }

        // Where the root may start: at the start of the word unless anything may come before it, at the end of the
        // word unless anything may come after it.
        var first = pattern.AnyAfter ? 0 : word.Length - root.Length;
        var last = pattern.AnyBefore ? word.Length - root.Length : 0;
        for (var at = first; at <= last; at++)
        {
            var hidden = 0;
            var fits = true;
            for (var i = 0; i < root.Length && fits; i++)
            {
                var c = word[at + i];
                if (c == Hidden && hiddenFits)
                {
                    hidden++;
                }
                else
                {
                    fits = c == root[i];
                }
            }

            if (fits && hidden * 2 <= root.Length)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The patterns of <paramref name="patterns"/> the words fit, skipping a word an exception fits; each pattern once.
    /// </summary>
    public static IReadOnlyList<LexiconPattern> Matches(
        IReadOnlyList<string> words, IEnumerable<LexiconPattern> patterns, IReadOnlyList<LexiconPattern> allowed)
    {
        ArgumentNullException.ThrowIfNull(words);
        ArgumentNullException.ThrowIfNull(patterns);
        ArgumentNullException.ThrowIfNull(allowed);
        var checkedWords = words.Where(w => !allowed.Any(a => Fits(w, a, hiddenFits: false))).ToList();
        return [.. patterns.Where(p => checkedWords.Any(w => Fits(w, p))).Distinct()];
    }

    private static void Flush(List<string> words, StringBuilder spelled, bool cyrillic)
    {
        if (cyrillic && spelled.Length >= SpelledOutMin)
        {
            words.Add(spelled.ToString());
        }

        spelled.Clear();
    }

    // The upper Latin letters first (B, H look like В, Н, their lower ones do not), then the lookalikes of the
    // antispam, then the letters and signs written for Russian ones in obscene words.
    private static char Lookalike(char raw)
    {
        var c = raw switch
        {
            'B' => 'в',
            'H' => 'н',
            _ => char.ToLowerInvariant(raw),
        };
        return c switch
        {
            'ё' => 'е',
            'a' or '@' => 'а',
            'c' or '$' => 'с',
            'e' => 'е',
            'o' or '0' => 'о',
            'p' => 'р',
            'x' => 'х',
            'y' => 'у',
            'k' => 'к',
            'm' => 'м',
            't' => 'т',
            'u' => 'и',
            'n' => 'п',
            'r' => 'г',
            '3' => 'з',
            '4' => 'ч',
            '6' => 'б',
            _ => c,
        };
    }

    // A word as written: letters, hidden letters, and the digits and signs Lookalike reads as letters.
    [GeneratedRegex(@"[\p{L}*@$0346]+")]
    private static partial Regex RawWordPattern();

    [GeneratedRegex(@"\p{IsCyrillic}")]
    private static partial Regex CyrillicPattern();

    [GeneratedRegex(@"^\p{L}+$")]
    private static partial Regex LettersPattern();
}
