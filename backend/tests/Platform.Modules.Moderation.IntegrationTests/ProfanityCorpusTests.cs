namespace Platform.Modules.Moderation.IntegrationTests;

/// <summary>
/// E15-18 (ADR-0173) without a database: the vocabulary filter on the corpus of reference phrases (<c>Corpus/</c>), its
/// normalization, hidden and spelled-out letters, the exceptions and the admin's entries.
/// </summary>
public sealed class ProfanityCorpusTests
{
    /// <summary>The share of the reference phrases the filter must recognise (ADR-0173).</summary>
    public const double RequiredRecall = 0.95;

    private static readonly SpamListSnapshot _noEntries = new(
        new Dictionary<string, string[]>(StringComparer.Ordinal), new Dictionary<string, string>(StringComparer.Ordinal));

    [Fact]
    public void TheReferencePhrasesAreRecognisedWithTheRequiredRecall()
    {
        var phrases = Corpus("positive.txt");
        var missed = phrases.Where(p => SpamText.LexiconMatches(_noEntries, p).Count == 0).ToList();

        var recall = 1 - ((double)missed.Count / phrases.Count);
        Assert.True(phrases.Count >= 100, $"The corpus has {phrases.Count} phrases, fewer than 100.");
        Assert.True(recall >= RequiredRecall, $"Recall {recall:P1}; missed: {string.Join(" | ", missed)}");
    }

    [Fact]
    public void TheExceptionPhrasesGiveNoFalsePositive()
    {
        var phrases = Corpus("negative.txt");
        var flagged = phrases
            .Select(p => (Phrase: p, Matches: SpamText.LexiconMatches(_noEntries, p)))
            .Where(p => p.Matches.Count > 0)
            .Select(p => $"{p.Phrase} → {string.Join(", ", p.Matches.Select(m => m.Value))}")
            .ToList();

        Assert.True(phrases.Count >= 100, $"The corpus has {phrases.Count} phrases, fewer than 100.");
        Assert.Empty(flagged);
    }

    [Fact]
    public void ObsceneWordsAndInsultsAreTheirOwnLists()
    {
        Assert.Equal([(SpamLists.Profanity, "*пизд*")], SpamText.LexiconMatches(_noEntries, "Пиздец"));
        Assert.Equal([(SpamLists.Insult, "дебил*")], SpamText.LexiconMatches(_noEntries, "Дебилы"));
    }

    [Theory]
    [InlineData("ХУЙ", "хуй")]
    [InlineData("Xyй", "хуй")]
    [InlineData("бл@ть", "блать")]
    [InlineData("Е6ать", "ебать")]
    [InlineData("пи3дец", "пиздец")]
    [InlineData("Хуууй", "хуй")]
    [InlineData("п**дец", "п**дец")]
    public void TextIsNormalizedHarderThanForStopWords(string text, string expected) =>
        Assert.Equal(expected, Lexicon.Normalize(text));

    [Fact]
    public void LettersWrittenApartAreOneWordAndShortRunsAreNot()
    {
        Assert.Equal(["хуй", "тебе"], Lexicon.Words("Х у й тебе"));
        Assert.Equal(["пиздец"], Lexicon.Words("п.и.з.д.е.ц"));
        Assert.Equal(["дом"], Lexicon.Words("я в дом"));
        Assert.Equal(["жирный"], Lexicon.Words("**жирный**"));
        Assert.Equal(["привет"], Lexicon.Words("<a data-mention=\"e6ab0c3d-4e6a\">x</a> привет ebay e b a"));
    }

    [Fact]
    public void AHiddenLetterStandsForOneLetterOfTheRootButNotForHalfOfIt()
    {
        var root = Lexicon.Pattern("*пизд*")!;

        Assert.True(Lexicon.Fits("п*здец", root));
        Assert.True(Lexicon.Fits("п**дец", root));
        Assert.False(Lexicon.Fits("п***ец", root));
        Assert.False(Lexicon.Fits("п*здец", root, hiddenFits: false));
    }

    [Fact]
    public void APatternIsAWordItsStartItsEndOrAnyPart()
    {
        Assert.True(Lexicon.Fits("лох", Lexicon.Pattern("лох")!));
        Assert.False(Lexicon.Fits("лохматый", Lexicon.Pattern("лох")!));
        Assert.True(Lexicon.Fits("блять", Lexicon.Pattern("бля*")!));
        Assert.False(Lexicon.Fits("употреблять", Lexicon.Pattern("бля*")!));
        Assert.True(Lexicon.Fits("нахуй", Lexicon.Pattern("*хуй")!));
        Assert.False(Lexicon.Fits("хуйня", Lexicon.Pattern("*хуй")!));
        Assert.True(Lexicon.Fits("охуеть", Lexicon.Pattern("*хуе*")!));
        Assert.Equal("*хуе*", Lexicon.Pattern(" *ХУЁ* ")!.ToString());
        Assert.Null(Lexicon.Pattern("два слова"));
        Assert.Null(Lexicon.Pattern("ы"));
        Assert.Null(Lexicon.Pattern("***"));
    }

    [Fact]
    public void TheAdminsEntriesAddToTheBuiltInVocabularyAndItsExceptions()
    {
        var snapshot = new SpamListSnapshot(
            new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                [SpamLists.Insult] = [SpamText.NormalizeEntry(SpamLists.Insult, "Балбес*")!],
                [SpamLists.ProfanityAllow] = [SpamText.NormalizeEntry(SpamLists.ProfanityAllow, "лох")!],
            },
            new Dictionary<string, string>(StringComparer.Ordinal));

        Assert.Equal([(SpamLists.Insult, "балбес*")], SpamText.LexiconMatches(snapshot, "Ну ты и балбесина"));
        Assert.Empty(SpamText.LexiconMatches(snapshot, "Лох — кустарник"));
        Assert.Empty(SpamText.LexiconMatches(snapshot, "Подстрахуй меня"));
        Assert.Equal(SpamActions.Reject, snapshot.ActionOf(SpamLists.Profanity));
        Assert.Equal(SpamActions.Review, snapshot.ActionOf(SpamLists.Insult));
    }

    [Fact]
    public void TheBuiltInVocabularyIsReadFromItsDataFiles()
    {
        var lexicon = LexiconSet.BuiltIn;

        Assert.Contains(lexicon.Obscene, p => p.ToString() == "*хуй*");
        Assert.Contains(lexicon.Insults, p => p.ToString() == "дебил*");
        Assert.Contains(lexicon.Allowed, p => p.ToString() == "*страху*");
        Assert.Throws<InvalidOperationException>(() => LexiconSet.Parse("# комментарий\nдва слова"));
    }

    private static List<string> Corpus(string file) =>
        [.. File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Corpus", file))
            .Select(line => line.Trim())
            .Where(line => line.Length > 0 && !line.StartsWith('#'))];
}
