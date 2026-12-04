using Microsoft.EntityFrameworkCore;

namespace Platform.Modules.Moderation;

/// <summary>
/// What a reader of the moderators' journal asks for (E15-13, ADR-0189): the lines of a post, an account (as an author,
/// banned or a topic's owner), a topic, an actor, an action, a kind, a period — any of them together — older than the
/// line <see cref="Before"/>, newest first, at most <see cref="Limit"/> of them.
/// </summary>
/// <param name="PostId">The post.</param>
/// <param name="AccountId">The post's author, the banned account or the topic's owner.</param>
/// <param name="TopicId">The topic.</param>
/// <param name="ActorId">The moderator or admin who acted.</param>
/// <param name="Action">What the line records.</param>
/// <param name="Kind">The kind of the line, such as <c>unpublish</c> or <c>ban_general</c>.</param>
/// <param name="From">The earliest moment, inclusive.</param>
/// <param name="To">The latest moment, exclusive.</param>
/// <param name="Before">The number of a line: only older lines are answered; the cursor of the next page.</param>
/// <param name="Limit">How many lines, 1 to <see cref="ModerationEndpoints.MaxJournalLines"/>.</param>
public sealed record JournalFilter(
    Guid? PostId = null,
    Guid? AccountId = null,
    Guid? TopicId = null,
    Guid? ActorId = null,
    JournalAction? Action = null,
    string? Kind = null,
    DateTimeOffset? From = null,
    DateTimeOffset? To = null,
    long? Before = null,
    int Limit = JournalSearch.DefaultLimit);

/// <summary>The rules of a request for the journal and the query it makes.</summary>
public static class JournalSearch
{
    /// <summary>How many lines a request without a limit gets.</summary>
    public const int DefaultLimit = 50;

    /// <summary>The names of the actions as the API writes them.</summary>
    public static IReadOnlyList<string> ActionNames { get; } =
        Enum.GetValues<JournalAction>().Select(NameOf).ToArray();

    /// <summary>The name of an action as the API writes it: <c>applied</c>, <c>lifted</c> and so on.</summary>
    public static string NameOf(JournalAction action) => action.ToString().ToLowerInvariant();

    /// <summary>
    /// The filter of a request, or the problems of it by parameter: an unknown action, a kind longer than a kind can be,
    /// a period that ends before it starts, a cursor that is not a line's number.
    /// </summary>
    public static (JournalFilter? Filter, Dictionary<string, string[]> Problems) Parse(
        Guid? postId,
        Guid? accountId,
        Guid? topicId,
        Guid? actorId,
        string? action,
        string? kind,
        DateTimeOffset? from,
        DateTimeOffset? to,
        long? before,
        int? limit)
    {
        var problems = new Dictionary<string, string[]>();
        JournalAction? parsed = null;
        if (!string.IsNullOrWhiteSpace(action))
        {
            var known = Enum.GetValues<JournalAction>().Where(a => NameOf(a) == action.Trim()).ToArray();
            if (known.Length == 0)
            {
                problems["action"] = [$"Неизвестное действие. Допустимы: {string.Join(", ", ActionNames)}."];
            }
            else
            {
                parsed = known[0];
            }
        }

        var trimmedKind = string.IsNullOrWhiteSpace(kind) ? null : kind.Trim();
        if (trimmedKind is { Length: > ModerationDbContext.KindMaxLength })
        {
            problems["kind"] = [$"Вид — не длиннее {ModerationDbContext.KindMaxLength} символов."];
        }

        if (from is { } start && to is { } end && end <= start)
        {
            problems["to"] = ["Конец периода должен быть позже начала."];
        }

        if (before is <= 0)
        {
            problems["before"] = ["Номер строки — положительное число."];
        }

        if (problems.Count > 0)
        {
            return (null, problems);
        }

        return (new JournalFilter(
            postId,
            accountId,
            topicId,
            actorId,
            parsed,
            trimmedKind,
            from?.ToUniversalTime(),
            to?.ToUniversalTime(),
            before,
            Math.Clamp(limit ?? DefaultLimit, 1, ModerationEndpoints.MaxJournalLines)), problems);
    }

    /// <summary>The lines the filter asks for, newest first.</summary>
    public static IQueryable<JournalEntry> Apply(IQueryable<JournalEntry> lines, JournalFilter filter)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(filter);
        if (filter.PostId is { } post)
        {
            lines = lines.Where(e => e.PostId == post);
        }

        if (filter.AccountId is { } account)
        {
            lines = lines.Where(e => e.AuthorAccountId == account);
        }

        if (filter.TopicId is { } topic)
        {
            lines = lines.Where(e => e.TopicId == topic);
        }

        if (filter.ActorId is { } actor)
        {
            lines = lines.Where(e => e.ActorAccountId == actor);
        }

        if (filter.Action is { } action)
        {
            lines = lines.Where(e => e.Action == action);
        }

        if (filter.Kind is { } kind)
        {
            lines = lines.Where(e => e.Kind == kind);
        }

        if (filter.From is { } from)
        {
            lines = lines.Where(e => e.At >= from);
        }

        if (filter.To is { } to)
        {
            lines = lines.Where(e => e.At < to);
        }

        if (filter.Before is { } before)
        {
            lines = lines.Where(e => e.Id < before);
        }

        return lines.OrderByDescending(e => e.Id)
            .Take(Math.Clamp(filter.Limit, 1, ModerationEndpoints.MaxJournalLines));
    }

    /// <summary>The lines the filter asks for, newest first, read without tracking.</summary>
    public static async Task<IReadOnlyList<JournalEntry>> ReadAsync(
        ModerationDbContext db, JournalFilter filter, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        return await Apply(db.Journal.AsNoTracking(), filter).ToListAsync(ct);
    }
}
