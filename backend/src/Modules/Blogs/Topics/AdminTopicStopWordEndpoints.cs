using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Platform.Http;
using Platform.Http.Problems;
using Platform.Messaging;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Blogs.Profiles;
using Platform.Modules.Identity.Contracts;

namespace Platform.Modules.Blogs.Topics;

/// <summary>A word of the stop list of topic names and addresses as «Справочники» shows it (E15-12b, ADR-0176).</summary>
/// <param name="Word">The word in the form it is compared in: lower case, <c>ё</c> as <c>е</c>.</param>
/// <param name="AddedAt">When it was added.</param>
public sealed record AdminTopicStopWord(string Word, DateTimeOffset AddedAt);

/// <summary>A word to add to the stop list (ADR-0176).</summary>
/// <param name="Word">One word of 2 to 32 letters and digits.</param>
public sealed record TopicStopWordInput(string? Word);

/// <summary>
/// <c>/api/v1/admin/dictionaries/topic-stop-words</c> (E15-12b, #544, FR-MOD, ADR-0084, ADR-0176): the administration
/// edits the stop list of topic names and addresses without a deploy, under <c>dictionaries.manage</c>. An edit holds for
/// names and addresses chosen after it; the topics and blogs there are keep theirs. The list may be empty: then only the
/// reserved addresses are refused.
/// </summary>
public sealed class AdminTopicStopWordEndpoints : IApiEndpoints
{
    /// <summary>The problem code of a word the list has already.</summary>
    public const string ExistsCode = "blogs.stop_word_exists";

    /// <summary>The problem code of a word the list does not have.</summary>
    public const string NotFoundCode = "blogs.stop_word_not_found";

    /// <summary>The problem code of adding to a full list.</summary>
    public const string LimitReachedCode = "blogs.stop_word_limit_reached";

    /// <summary>The most words of the list; first values from the setting beyond it stay, but nothing is added.</summary>
    public const int MaxWords = 500;

    /// <summary>The shortest word an administrator may add: one letter would refuse almost every name.</summary>
    public const int WordMinLength = 2;

    private const string _exemption = "Editing a directory is an admin's act, not the account's own content.";

    public void MapV1(IEndpointRouteBuilder v1)
    {
        var words = v1.MapGroup("/admin/dictionaries/topic-stop-words").WithTags("Admin")
            .RequireAuthorization(Permissions.Policy(Permissions.DictionariesManage));
        words.MapGet(string.Empty, ListAsync)
            .Produces<AdminTopicStopWord[]>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithName("ListAdminTopicStopWords")
            .WithSummary("Lists the stop list of topic names and addresses, by the alphabet");
        words.MapPost(string.Empty, AddAsync)
            .AllowedWhileRestricted(_exemption)
            .Produces<AdminTopicStopWord>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("AddAdminTopicStopWord")
            .WithSummary("Adds a word: a new topic's name or address with a word that starts with it is refused");
        words.MapDelete("/{word}", RemoveAsync)
            .AllowedWhileRestricted(_exemption)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("RemoveAdminTopicStopWord")
            .WithSummary("Removes a word from the stop list for good");
    }

    /// <summary>
    /// The word in the form it is compared in, or <c>null</c> when it is not one word of <see cref="WordMinLength"/> to
    /// <see cref="TopicCreationRules.StopWordMaxLength"/> letters and digits.
    /// </summary>
    public static string? Read(string? input)
    {
        var word = TopicCreationRules.Normalize(input ?? string.Empty);
        return word.Length >= WordMinLength && TopicCreationRules.CanMatch(word) ? word : null;
    }

    private static async Task<IResult> ListAsync(TopicStopList list, BlogsDbContext db, CancellationToken ct)
    {
        await list.FillOnceAsync(ct);
        var words = await db.TopicStopWords.AsNoTracking().ToListAsync(ct);
        return TypedResults.Ok(words.OrderBy(w => w.Word, StringComparer.Ordinal).Select(View).ToArray());
    }

    private static async Task<IResult> AddAsync(
        TopicStopWordInput input,
        ClaimsPrincipal user,
        TopicStopList list,
        BlogsDbContext db,
        IModuleOutbox<BlogsDbContext> outbox,
        TimeProvider time,
        CancellationToken ct)
    {
        if (Read(input.Word) is not { } word)
        {
            return ApiProblems.Validation(new Dictionary<string, string[]>
            {
                ["word"] =
                [
                    $"Одно слово: от {WordMinLength} до {TopicCreationRules.StopWordMaxLength} букв и цифр, без пробелов и знаков.",
                ],
            });
        }

        // Before the save: a word added to a list not filled yet would be alone in it.
        var words = await list.WordsAsync(ct);
        if (words.Contains(word))
        {
            return ExistsProblem();
        }

        if (words.Count >= MaxWords)
        {
            return ApiProblems.Conflict(LimitReachedCode, $"В списке уже {MaxWords} слов: сначала удалите лишние.");
        }

        var now = time.GetUtcNow();
        var actor = ProfileEndpoints.AccountOf(user) ?? Guid.Empty;
        var entry = TopicStopWord.Add(word, actor, now);
        db.TopicStopWords.Add(entry);
        // The edit and its line of the moderators' journal are one change (ADR-0189).
        await outbox.Publish(new TopicStopWordEdited(word, actor, "добавлено", now), ct);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: BlogsDbContext.TopicStopWordKey,
        })
        {
            // Someone added the word between the check and the save.
            return ExistsProblem();
        }

        return TypedResults.Created(
            $"/api/v1/admin/dictionaries/topic-stop-words/{Uri.EscapeDataString(word)}", View(entry));
    }

    private static async Task<IResult> RemoveAsync(
        string word,
        ClaimsPrincipal user,
        TopicStopList list,
        BlogsDbContext db,
        IModuleOutbox<BlogsDbContext> outbox,
        TimeProvider time,
        CancellationToken ct)
    {
        await list.FillOnceAsync(ct);
        if (await db.TopicStopWords.SingleOrDefaultAsync(w => w.Word == word, ct) is not { } entry)
        {
            return ApiProblems.NotFound(NotFoundCode);
        }

        db.TopicStopWords.Remove(entry);
        await outbox.Publish(
            new TopicStopWordEdited(word, ProfileEndpoints.AccountOf(user) ?? Guid.Empty, "удалено", time.GetUtcNow()), ct);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Someone removed the word between the read and the save.
            return ApiProblems.NotFound(NotFoundCode);
        }

        return TypedResults.NoContent();
    }

    private static IResult ExistsProblem() => ApiProblems.Conflict(ExistsCode, "Это слово уже в списке.");

    private static AdminTopicStopWord View(TopicStopWord w) => new(w.Word, w.AddedAt);
}
