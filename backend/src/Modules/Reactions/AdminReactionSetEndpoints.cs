using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Platform.Http;
using Platform.Http.Problems;
using Platform.Messaging;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Reactions.Contracts;

namespace Platform.Modules.Reactions;

/// <summary>An entry of the directory of reactions as the admin panel's «Справочники» shows it (E15-12, ADR-0176).</summary>
/// <param name="Code">The code of the reaction and of its picture; it never changes.</param>
/// <param name="Title">The name a person sees and a screen reader reads.</param>
/// <param name="Position">The place in the set, from 1.</param>
/// <param name="Enabled">The platform offers it.</param>
/// <param name="HasPicture">This build has its picture; a code without one is never offered (ADR-0095).</param>
public sealed record AdminReactionSetEntry(string Code, string Title, int Position, bool Enabled, bool HasPicture);

/// <summary>What an administrator changes in an entry of the directory of reactions (ADR-0176): every field.</summary>
/// <param name="Title">The name: from 1 to 40 characters.</param>
/// <param name="Position">The place: from 1 to <see cref="AdminReactionSetEndpoints.MaxPosition"/>.</param>
/// <param name="Enabled">Whether the platform offers it.</param>
public sealed record ReactionSetEntryInput(string? Title, int Position, bool Enabled);

/// <summary>
/// <c>/api/v1/admin/dictionaries/reactions</c> (E15-12, FR-MOD, ADR-0095, ADR-0176): the administration edits the set of
/// reactions without a deploy, under <c>dictionaries.manage</c>. The names, the order and which reactions are offered
/// change; the codes come with their pictures in the code (<see cref="ReactionGraphics"/>), so none is added or removed
/// here. The set is read from the table on every request, so a change shows at once.
/// </summary>
public sealed class AdminReactionSetEndpoints : IApiEndpoints
{
    /// <summary>The problem code of a code the directory does not have.</summary>
    public const string EntryNotFoundCode = "reactions.set_entry_not_found";

    /// <summary>The problem code of turning off the last offered reaction.</summary>
    public const string LastEnabledCode = "reactions.set_last_enabled";

    /// <summary>The highest place in the set.</summary>
    public const int MaxPosition = 99;

    public void MapV1(IEndpointRouteBuilder v1)
    {
        var set = v1.MapGroup("/admin/dictionaries/reactions").WithTags("Admin")
            .RequireAuthorization(Permissions.Policy(Permissions.DictionariesManage));
        set.MapGet(string.Empty, ListAsync)
            .Produces<AdminReactionSetEntry[]>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithName("ListAdminReactionSet")
            .WithSummary("Lists every entry of the directory of reactions, the ones not offered too, in their order");
        set.MapPut("/{code}", UpdateAsync)
            .AllowedWhileRestricted("Editing a directory is an admin's act, not the account's own content.")
            .Produces<AdminReactionSetEntry>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("UpdateAdminReactionSetEntry")
            .WithSummary("Changes the name, the place and whether a reaction is offered");
    }

    /// <summary>The problems of <paramref name="input"/> by field; empty when it is valid.</summary>
    public static Dictionary<string, string[]> Problems(ReactionSetEntryInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var errors = new Dictionary<string, string[]>();
        var title = input.Title?.Trim();
        if (string.IsNullOrEmpty(title) || title.Length > ReactionSetEntry.TitleMaxLength)
        {
            errors["title"] = [$"Название — от 1 до {ReactionSetEntry.TitleMaxLength} символов."];
        }

        if (input.Position is < 1 or > MaxPosition)
        {
            errors["position"] = [$"Место — от 1 до {MaxPosition}."];
        }

        return errors;
    }

    private static async Task<IResult> ListAsync(ReactionsDbContext db, CancellationToken ct)
    {
        var entries = await db.ReactionSet.AsNoTracking()
            .OrderBy(e => e.Position).ThenBy(e => e.Code)
            .ToListAsync(ct);
        return TypedResults.Ok(entries.Select(View).ToArray());
    }

    /// <summary>
    /// What an edit changes in an entry, in words, for the moderators' journal (ADR-0189); <c>null</c> when it changes
    /// nothing.
    /// </summary>
    public static string? ChangeOf(string title, int position, bool enabled, ReactionSetEntryInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var changes = new List<string>();
        var newTitle = input.Title?.Trim() ?? string.Empty;
        if (newTitle != title)
        {
            changes.Add($"название «{title}» → «{newTitle}»");
        }

        if (input.Position != position)
        {
            changes.Add($"место {position} → {input.Position}");
        }

        if (input.Enabled != enabled)
        {
            changes.Add(input.Enabled ? "включена" : "выключена");
        }

        return changes.Count == 0 ? null : string.Join(", ", changes);
    }

    private static async Task<IResult> UpdateAsync(
        string code,
        ReactionSetEntryInput input,
        ClaimsPrincipal user,
        ReactionsDbContext db,
        IModuleOutbox<ReactionsDbContext> outbox,
        TimeProvider time,
        CancellationToken ct)
    {
        if (await db.ReactionSet.SingleOrDefaultAsync(e => e.Code == code, ct) is not { } entry)
        {
            return ApiProblems.NotFound(EntryNotFoundCode);
        }

        if (Problems(input) is { Count: > 0 } errors)
        {
            return ApiProblems.Validation(errors);
        }

        // The set is never empty: the reactions under posts and comments would have nothing to offer.
        if (entry.Enabled && !input.Enabled
            && !await db.ReactionSet.AnyAsync(e => e.Code != code && e.Enabled, ct))
        {
            return ApiProblems.Conflict(LastEnabledCode, "Хотя бы одна реакция должна предлагаться.");
        }

        // Every real change goes into the moderators' journal in the same save (ADR-0189).
        if (ChangeOf(entry.Title, entry.Position, entry.Enabled, input) is { } change)
        {
            await outbox.Publish(new ReactionSetEdited(code, AccountOf(user), change, time.GetUtcNow()), ct);
        }

        entry.Title = input.Title!.Trim();
        entry.Position = input.Position;
        entry.Enabled = input.Enabled;
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(View(entry));
    }

    private static Guid AccountOf(ClaimsPrincipal user) =>
        Guid.TryParse((user.FindFirst("sub") ?? user.FindFirst(ClaimTypes.NameIdentifier))?.Value, out var id)
            ? id
            : Guid.Empty;

    private static AdminReactionSetEntry View(ReactionSetEntry e) =>
        new(e.Code, e.Title, e.Position, e.Enabled, ReactionGraphics.Has(e.Code));
}
