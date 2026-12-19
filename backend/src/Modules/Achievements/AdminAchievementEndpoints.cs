using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Platform.Http;
using Platform.Http.Problems;
using Platform.Messaging;
using Platform.Modules.Achievements.Contracts;
using Platform.Modules.Identity.Contracts;

namespace Platform.Modules.Achievements;

/// <summary>A rule of an achievement as the admin panel's «Ачивки» shows it (E16-14b, ADR-0260).</summary>
/// <param name="Key">The stable name of the rule; it never changes.</param>
/// <param name="Title">The name a reader sees.</param>
/// <param name="Description">What it is given for.</param>
/// <param name="Metric">What it counts: <c>posts_published</c>, <c>comments_written</c> or <c>subscribers_gained</c>; it never changes.</param>
/// <param name="Threshold">The count that earns it.</param>
/// <param name="Position">The place in the showcase: the lower comes first.</param>
/// <param name="Enabled">Whether it is given; those who earned it keep it either way.</param>
public sealed record AdminAchievementView(
    string Key, string Title, string Description, string Metric, int Threshold, int Position, bool Enabled);

/// <summary>What an administrator changes in a rule (ADR-0260): every field.</summary>
/// <param name="Title">The name: from 1 to 100 characters.</param>
/// <param name="Description">What it is given for: from 1 to 300 characters.</param>
/// <param name="Threshold">The count that earns it: from 1 to <see cref="AdminAchievementEndpoints.MaxThreshold"/>.</param>
/// <param name="Position">The place: from 1 to <see cref="AdminAchievementEndpoints.MaxPosition"/>.</param>
/// <param name="Enabled">Whether it is given.</param>
public sealed record AchievementRuleInput(string? Title, string? Description, int Threshold, int Position, bool Enabled);

/// <summary>A new rule (ADR-0260): the fields of an edit, its stable name and what it counts.</summary>
/// <param name="Key">The stable name: from 2 to 64 lowercase Latin letters, digits and hyphens, a letter first.</param>
/// <param name="Metric">What it counts: one of the metrics the platform counts already.</param>
/// <param name="Title">The name: from 1 to 100 characters.</param>
/// <param name="Description">What it is given for: from 1 to 300 characters.</param>
/// <param name="Threshold">The count that earns it: from 1 to <see cref="AdminAchievementEndpoints.MaxThreshold"/>.</param>
/// <param name="Position">The place: from 1 to <see cref="AdminAchievementEndpoints.MaxPosition"/>.</param>
/// <param name="Enabled">Whether it is given.</param>
public sealed record NewAchievementRuleInput(
    string? Key, string? Metric, string? Title, string? Description, int Threshold, int Position, bool Enabled);

/// <summary>
/// <c>/api/v1/admin/achievements</c> (E16-14b, ADR-0260): an administrator edits the rules of the achievements without a
/// release, under <c>achievements.manage</c>. The key and what a rule counts are set once, when it is added: people hold
/// the mark for that. A rule is turned off, not deleted, so nobody loses what they earned. The workers read the rules
/// with every contribution, so a change applies from the next one.
/// </summary>
public sealed partial class AdminAchievementEndpoints : IApiEndpoints
{
    /// <summary>The problem code of a key no rule has.</summary>
    public const string RuleNotFoundCode = "achievements.rule_not_found";

    /// <summary>The problem code of a new rule whose key is taken.</summary>
    public const string KeyTakenCode = "achievements.key_taken";

    /// <summary>The highest threshold.</summary>
    public const int MaxThreshold = 1_000_000;

    /// <summary>The highest place in the showcase.</summary>
    public const int MaxPosition = 999;

    private const string _restrictedReason = "Editing the rules is an admin's act, not the account's own content.";

    // What the platform counts (ADR-0260): the codes of the API and the words of the journal.
    private static readonly (AchievementMetric Metric, string Code, string Title)[] _metrics =
    [
        (AchievementMetric.PostsPublished, "posts_published", "опубликованные посты"),
        (AchievementMetric.CommentsWritten, "comments_written", "написанные комментарии"),
        (AchievementMetric.SubscribersGained, "subscribers_gained", "подписчики личного блога"),
    ];

    public void MapV1(IEndpointRouteBuilder v1)
    {
        var rules = v1.MapGroup("/admin/achievements").WithTags("Admin")
            .RequireAuthorization(Permissions.Policy(Permissions.AchievementsManage));
        rules.MapGet(string.Empty, ListAsync)
            .Produces<AdminAchievementView[]>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithName("ListAdminAchievements")
            .WithSummary("Lists every rule of the achievements, the ones turned off too, in the showcase's order");
        rules.MapPost(string.Empty, CreateAsync)
            .AllowedWhileRestricted(_restrictedReason)
            .Produces<AdminAchievementView>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("CreateAdminAchievement")
            .WithSummary("Adds a rule over one of the metrics the platform counts");
        rules.MapPut("/{key}", UpdateAsync)
            .AllowedWhileRestricted(_restrictedReason)
            .Produces<AdminAchievementView>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("UpdateAdminAchievement")
            .WithSummary("Changes the name, the description, the threshold, the place and whether a rule is given");
    }

    /// <summary>The problems of an edit by field; empty when it is valid.</summary>
    public static Dictionary<string, string[]> Problems(AchievementRuleInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var errors = new Dictionary<string, string[]>();
        var title = input.Title?.Trim();
        if (string.IsNullOrEmpty(title) || title.Length > Achievement.TitleMaxLength)
        {
            errors["title"] = [$"Название — от 1 до {Achievement.TitleMaxLength} символов."];
        }

        var description = input.Description?.Trim();
        if (string.IsNullOrEmpty(description) || description.Length > Achievement.DescriptionMaxLength)
        {
            errors["description"] = [$"Описание — от 1 до {Achievement.DescriptionMaxLength} символов."];
        }

        if (input.Threshold is < 1 or > MaxThreshold)
        {
            errors["threshold"] = [$"Порог — от 1 до {MaxThreshold}."];
        }

        if (input.Position is < 1 or > MaxPosition)
        {
            errors["position"] = [$"Место — от 1 до {MaxPosition}."];
        }

        return errors;
    }

    /// <summary>The problems of a new rule by field; empty when it is valid.</summary>
    public static Dictionary<string, string[]> Problems(NewAchievementRuleInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var errors = Problems(EditOf(input));
        if (input.Key is null || !KeyPattern().IsMatch(input.Key))
        {
            errors["key"] =
                [$"Ключ — от 2 до {Achievement.KeyMaxLength} строчных латинских букв, цифр и дефисов, первая — буква."];
        }

        if (!_metrics.Any(m => m.Code == input.Metric))
        {
            errors["metric"] = ["Выберите, что считать: посты, комментарии или подписчиков."];
        }

        return errors;
    }

    /// <summary>
    /// What an edit changes in <paramref name="rule"/>, in words, for the moderators' journal (ADR-0189); <c>null</c>
    /// when it changes nothing. The long texts come last: the journal cuts a note that does not fit.
    /// </summary>
    public static string? ChangeOf(Achievement rule, AchievementRuleInput input)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(input);
        var changes = new List<string>();
        if (input.Enabled != rule.Enabled)
        {
            changes.Add(input.Enabled ? "включена" : "выключена");
        }

        if (input.Threshold != rule.Threshold)
        {
            changes.Add($"порог {rule.Threshold} → {input.Threshold}");
        }

        if (input.Position != rule.Position)
        {
            changes.Add($"место {rule.Position} → {input.Position}");
        }

        var title = input.Title?.Trim() ?? string.Empty;
        if (title != rule.Title)
        {
            changes.Add($"название «{rule.Title}» → «{title}»");
        }

        var description = input.Description?.Trim() ?? string.Empty;
        if (description != rule.Description)
        {
            changes.Add($"описание «{rule.Description}» → «{description}»");
        }

        return changes.Count == 0 ? null : string.Join(", ", changes);
    }

    private static async Task<IResult> ListAsync(AchievementsDbContext db, CancellationToken ct)
    {
        var rules = await db.Achievements.AsNoTracking()
            .OrderBy(a => a.Position).ThenBy(a => a.Key)
            .ToListAsync(ct);
        return TypedResults.Ok(rules.Select(View).ToArray());
    }

    private static async Task<IResult> CreateAsync(
        NewAchievementRuleInput input,
        ClaimsPrincipal user,
        AchievementsDbContext db,
        IModuleOutbox<AchievementsDbContext> outbox,
        TimeProvider time,
        CancellationToken ct)
    {
        if (Problems(input) is { Count: > 0 } errors)
        {
            return ApiProblems.Validation(errors);
        }

        var key = input.Key!;
        if (await db.Achievements.AnyAsync(a => a.Key == key, ct))
        {
            return KeyTaken();
        }

        var metric = _metrics.Single(m => m.Code == input.Metric);
        var rule = new Achievement { Key = key, Title = string.Empty, Description = string.Empty, Metric = metric.Metric };
        Apply(rule, EditOf(input));
        db.Achievements.Add(rule);
        var state = rule.Enabled ? string.Empty : ", выключена";
        await outbox.Publish(
            new AchievementRuleEdited(
                key,
                AccountOf(user),
                $"добавлена «{rule.Title}»: {metric.Title}, порог {rule.Threshold}, место {rule.Position}{state}",
                time.GetUtcNow()),
            ct);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: AchievementsDbContext.RuleKeyConstraint,
        })
        {
            // Another administrator added the same key between the check and the save.
            return KeyTaken();
        }

        return TypedResults.Created((string?)null, View(rule));
    }

    private static async Task<IResult> UpdateAsync(
        string key,
        AchievementRuleInput input,
        ClaimsPrincipal user,
        AchievementsDbContext db,
        IModuleOutbox<AchievementsDbContext> outbox,
        TimeProvider time,
        CancellationToken ct)
    {
        if (await db.Achievements.SingleOrDefaultAsync(a => a.Key == key, ct) is not { } rule)
        {
            return ApiProblems.NotFound(RuleNotFoundCode, "Такой ачивки нет.");
        }

        if (Problems(input) is { Count: > 0 } errors)
        {
            return ApiProblems.Validation(errors);
        }

        // Every real change goes into the moderators' journal in the same save (ADR-0189).
        if (ChangeOf(rule, input) is { } change)
        {
            await outbox.Publish(new AchievementRuleEdited(key, AccountOf(user), change, time.GetUtcNow()), ct);
            Apply(rule, input);
            await db.SaveChangesAsync(ct);
        }

        return TypedResults.Ok(View(rule));
    }

    private static IResult KeyTaken() => ApiProblems.Conflict(KeyTakenCode, "Ачивка с таким ключом уже есть.");

    private static AchievementRuleInput EditOf(NewAchievementRuleInput input) =>
        new(input.Title, input.Description, input.Threshold, input.Position, input.Enabled);

    private static void Apply(Achievement rule, AchievementRuleInput input)
    {
        rule.Title = input.Title!.Trim();
        rule.Description = input.Description!.Trim();
        rule.Threshold = input.Threshold;
        rule.Position = input.Position;
        rule.Enabled = input.Enabled;
    }

    private static Guid AccountOf(ClaimsPrincipal user) =>
        Guid.TryParse((user.FindFirst("sub") ?? user.FindFirst(ClaimTypes.NameIdentifier))?.Value, out var id)
            ? id
            : Guid.Empty;

    private static AdminAchievementView View(Achievement a) => new(
        a.Key, a.Title, a.Description, _metrics.Single(m => m.Metric == a.Metric).Code, a.Threshold, a.Position, a.Enabled);

    [GeneratedRegex(@"\A[a-z][a-z0-9-]{1,63}\z", RegexOptions.CultureInvariant)]
    private static partial Regex KeyPattern();
}
