using Microsoft.EntityFrameworkCore;

namespace Platform.Modules.Blogs.Topics;

/// <summary>
/// A word of the stop list of topic names and addresses (E15-12b, #544, ADR-0176): a word of a topic's name, or of the
/// address of a topic or a personal blog, that starts with it is refused.
/// </summary>
public sealed class TopicStopWord
{
    private TopicStopWord()
    {
    }

    /// <summary>The word in the form of <see cref="TopicCreationRules.Normalize"/>; the key.</summary>
    public string Word { get; private set; } = string.Empty;

    /// <summary>The administrator who added it; <c>null</c> for a first value from the setting.</summary>
    public Guid? AddedBy { get; private set; }

    public DateTimeOffset AddedAt { get; private set; }

    public static TopicStopWord Add(string word, Guid by, DateTimeOffset at) =>
        new() { Word = word, AddedBy = by, AddedAt = at };
}

/// <summary>
/// The mark that the stop list took its first values from the setting (ADR-0176): one row. While it is there the setting
/// is not read, so a word an administrator removed does not come back.
/// </summary>
public sealed class TopicStopListFill
{
    /// <summary>The key of the only row.</summary>
    public const int OnlyId = 1;

    public int Id { get; private set; }

    public DateTimeOffset FilledAt { get; private set; }
}

/// <summary>
/// The stop list in the database (E15-12b, ADR-0176). It is read on every check of a new name or address, without a
/// cache, as the set of reactions is: the checks are rare, and every instance sees an edit at once. The first read of a
/// new database fills it from <see cref="TopicLimits.InitialStopWords"/>.
/// </summary>
public sealed class TopicStopList(BlogsDbContext db, TopicLimits limits, TimeProvider time)
{
    /// <summary>The words, for <see cref="TopicCreationRules.StopWordIn"/>.</summary>
    public async Task<IReadOnlyList<string>> WordsAsync(CancellationToken ct)
    {
        await FillOnceAsync(ct);
        return await db.TopicStopWords.AsNoTracking().Select(w => w.Word).ToListAsync(ct);
    }

    /// <summary>
    /// Takes the first values from the setting unless that was done before. One statement writes the mark and the words:
    /// of two instances at once the second waits for the first and adds nothing.
    /// </summary>
    public async Task FillOnceAsync(CancellationToken ct)
    {
        if (await db.TopicStopListFills.AsNoTracking().AnyAsync(ct))
        {
            return;
        }

        // An entry of the setting that no word can start with (of several words, or too long) never worked: it is left out.
        var words = limits.InitialStopWords.Where(TopicCreationRules.CanMatch).ToArray();
        var now = time.GetUtcNow();
        await db.Database.ExecuteSqlAsync(
            $"""
            WITH fill AS (
                INSERT INTO blogs.topic_stop_list_fills (id, filled_at) VALUES ({TopicStopListFill.OnlyId}, {now})
                ON CONFLICT DO NOTHING RETURNING id
            )
            INSERT INTO blogs.topic_stop_words (word, added_by, added_at)
            SELECT word, NULL, {now} FROM fill CROSS JOIN unnest({words}) AS word
            ON CONFLICT DO NOTHING
            """,
            ct);
    }
}
