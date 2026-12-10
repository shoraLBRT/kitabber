using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Platform.Http;
using Platform.Http.Problems;
using Platform.Modules.Blogs.Contracts;

namespace Platform.Modules.Posts.Telegram;

/// <summary>A post of the channel that was skipped or failed.</summary>
/// <param name="Message">Its number in the channel.</param>
/// <param name="Outcome"><c>skipped</c> or <c>failed</c>.</param>
/// <param name="Reason">
/// <c>repost</c>, <c>link_code</c>, <c>empty</c>, <c>already_there</c> (skipped); <c>invalid</c> or <c>rejected</c> by the
/// filters of the platform (failed).
/// </param>
/// <param name="Url">The original in Telegram.</param>
public sealed record TelegramImportProblemView(int Message, string Outcome, string Reason, string? Url);

/// <summary>What to carry over when a new import starts (#660, ADR-0247); every field may be left out.</summary>
/// <param name="Since">Only posts sent at or after this moment; left out — the whole history.</param>
/// <param name="CopyMedia">Copy the photos, videos and files (the default); <c>false</c> — a note with a link instead.</param>
/// <param name="IncludeReposts">Carry reposts of other channels too; left out — they are skipped.</param>
/// <param name="ImportComments">
/// Carry the comments of the discussion group under the posts (the default; ADR-0255) — while the channel takes guest
/// comments; <c>false</c> — the posts only.
/// </param>
public sealed record TelegramImportRequest(
    DateTimeOffset? Since = null, bool? CopyMedia = null, bool? IncludeReposts = null, bool? ImportComments = null);

/// <summary>An import of a channel's history and its report.</summary>
/// <param name="Status"><c>running</c>, <c>finished</c> or <c>stopped</c>.</param>
/// <param name="StopReason"><c>unlinked</c>, <c>no_access</c> or <c>unavailable</c> for a stopped import.</param>
/// <param name="Since">The chosen start of the period; <c>null</c> — the whole history.</param>
/// <param name="CopyMedia">Whether the files are copied.</param>
/// <param name="IncludeReposts">Whether reposts of other channels are carried.</param>
/// <param name="ImportComments">Whether the comments under the posts are carried.</param>
/// <param name="CommentsFailure">
/// <c>no_access</c> or <c>unavailable</c> when the gateway could not read the comments of some post; <c>null</c> otherwise.
/// </param>
/// <param name="Progress">The share of the history read, 0–100; <c>null</c> before the first page.</param>
/// <param name="Imported">Posts carried over.</param>
/// <param name="Skipped">Posts left out: reposts, the code of the link, empty ones and those already there.</param>
/// <param name="Failed">Posts that could not be carried over.</param>
/// <param name="Problems">The skipped and failed posts, newest first, at most <see cref="TelegramImportEndpoints.ProblemLimit"/>.</param>
public sealed record TelegramImportView(
    Guid Id,
    string Channel,
    string Status,
    string Source,
    string? StopReason,
    DateTimeOffset? Since,
    bool CopyMedia,
    bool IncludeReposts,
    bool ImportComments,
    string? CommentsFailure,
    int? Progress,
    int Imported,
    int Skipped,
    int Failed,
    DateTimeOffset StartedAt,
    DateTimeOffset? FinishedAt,
    IReadOnlyList<TelegramImportProblemView> Problems);

/// <summary>
/// <c>/api/v1/profiles/me/channels/{channel}/import</c> (E19-07, FR-TG-2, ADR-0241): the import of the history of a
/// channel linked to the signed-in account's personal blog. Starting it is one request; the workers carry the posts over
/// in the background, and the same address tells the progress and the report. Starting a stopped import goes on from
/// where it stopped with the choices it was started with; starting a running one changes nothing. The choices of the
/// body (#660, ADR-0247) apply only to a new import.
/// </summary>
public sealed class TelegramImportEndpoints : IApiEndpoints
{
    public const string NotLinked = "channel_not_linked";

    /// <summary>The most skipped and failed posts the report lists.</summary>
    public const int ProblemLimit = 200;

    public const string ImportRunning = "import_running";

    public const string ArchiveInvalid = "archive_invalid";

    public const string ArchiveNotChannel = "archive_not_channel";

    public const string ArchiveWrongChannel = "archive_wrong_channel";

    public const string ArchiveTooLarge = "archive_too_large";

    // The boundary and the fields of the form around the archive.
    private const long _multipartOverhead = 64 * 1024;

    public void MapV1(IEndpointRouteBuilder v1)
    {
        var import = v1.MapGroup("/profiles/me/channels/{channel}/import").WithTags("Profiles").RequireAuthorization();
        import.MapPost("", StartAsync)
            .RequiresUnrestrictedAccount()
            .Produces<TelegramImportView>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("StartChannelImport")
            .WithSummary("Starts carrying the channel's history over into the blog, or goes on with a stopped import");
        var archiveLimit = TelegramArchiveLimits.Default.MaxBytes + _multipartOverhead;
        import.MapPost("/archive", StartFromArchiveAsync)
            .RequiresUnrestrictedAccount()
            // The API signs requests in by bearer token (ADR-0018), never by a cookie alone: no CSRF to guard against.
            .DisableAntiforgery()
            .WithMetadata(new RequestBodyLimit(archiveLimit))
            .WithFormOptions(multipartBodyLengthLimit: archiveLimit)
            .Produces<TelegramImportView>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("StartChannelImportFromArchive")
            .WithSummary("Starts carrying the channel's history over from a Telegram Desktop export (a ZIP with result.json)");
        import.MapGet("", GetAsync)
            .Produces<TelegramImportView>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetChannelImport")
            .WithSummary("The latest import of the channel: its progress and report");
    }

    private static async Task<IResult> StartAsync(
        string channel,
        TelegramImportRequest? request,
        ClaimsPrincipal user,
        PostsDbContext db,
        IBlogDirectory blogs,
        IBlogChannels channels,
        TimeProvider time,
        CancellationToken ct)
    {
        if (PostEndpoints.AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        var blog = await blogs.EnsurePersonalBlogAsync(account, ct);
        if (!long.TryParse(channel, out _) || await channels.BlogOfAsync(channel, ct) != blog.Id)
        {
            return ApiProblems.NotFound(NotLinked, "Канал не привязан к вашему блогу.");
        }

        var now = time.GetUtcNow();
        var import = await LatestAsync(db, account, channel, ct);
        if (import is null || import.Status == TelegramImportStatus.Finished || import.BlogId != blog.Id)
        {
            var choices = new TelegramImportChoices(
                request?.Since, request?.CopyMedia ?? true, request?.IncludeReposts ?? false, request?.ImportComments ?? true);
            import = TelegramImport.Start(account, blog.Id, channel, choices, now);
            db.TelegramImports.Add(import);
        }
        else
        {
            import.Resume(now);
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Two starts at once: the other one runs.
            db.ChangeTracker.Clear();
            import = (await LatestAsync(db, account, channel, ct))!;
        }

        return TypedResults.Accepted($"/api/v1/profiles/me/channels/{channel}/import", await ViewAsync(db, import, ct));
    }

    private static async Task<IResult> StartFromArchiveAsync(
        string channel,
        [FromForm] IFormFile? archive,
        [FromForm] DateTimeOffset? since,
        [FromForm] bool? copyMedia,
        [FromForm] bool? includeReposts,
        [FromForm] bool? importComments,
        ClaimsPrincipal user,
        PostsDbContext db,
        IBlogDirectory blogs,
        IBlogChannels channels,
        TelegramArchives archives,
        CancellationToken ct)
    {
        if (PostEndpoints.AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        var blog = await blogs.EnsurePersonalBlogAsync(account, ct);
        if (!long.TryParse(channel, out _) || await channels.BlogOfAsync(channel, ct) != blog.Id)
        {
            return ApiProblems.NotFound(NotLinked, "Канал не привязан к вашему блогу.");
        }

        if (archive is null || archive.Length == 0)
        {
            return ApiProblems.Unprocessable(ArchiveInvalid, "Выберите архив экспорта: ZIP с файлом result.json.");
        }

        await using var content = archive.OpenReadStream();
        var started = await archives.StartAsync(
            account, blog.Id, channel, content, new TelegramImportChoices(since, copyMedia ?? true, includeReposts ?? false, importComments ?? true),
            ct);
        return started switch
        {
            { Import: { } import } => TypedResults.Accepted(
                $"/api/v1/profiles/me/channels/{channel}/import", await ViewAsync(db, import, ct)),
            { Problem: TelegramArchiveProblem.Running } => ApiProblems.Conflict(ImportRunning, "Перенос этого канала уже идёт."),
            { Problem: TelegramArchiveProblem.NotChannel } => ApiProblems.Unprocessable(
                ArchiveNotChannel, "В архиве не канал. Выгрузите историю канала в Telegram Desktop в формате JSON."),
            { Problem: TelegramArchiveProblem.WrongChannel } => ApiProblems.Unprocessable(
                ArchiveWrongChannel, "Архив выгружен из другого канала, а не из привязанного."),
            { Problem: TelegramArchiveProblem.TooLarge } => ApiProblems.Problem(
                StatusCodes.Status413PayloadTooLarge, ArchiveTooLarge, "Архив слишком большой",
                "Распакованный архив больше допустимого. Выгрузите канал без больших файлов или за меньший период."),
            _ => ApiProblems.Unprocessable(ArchiveInvalid, "Это не архив экспорта Telegram Desktop: нужен ZIP с файлом result.json."),
        };
    }

    private static async Task<IResult> GetAsync(string channel, ClaimsPrincipal user, PostsDbContext db, CancellationToken ct)
    {
        if (PostEndpoints.AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        return await LatestAsync(db, account, channel, ct) is { } import
            ? TypedResults.Ok(await ViewAsync(db, import, ct))
            : ApiProblems.NotFound(detail: "Этот канал ещё не переносили.");
    }

    private static Task<TelegramImport?> LatestAsync(PostsDbContext db, Guid account, string channel, CancellationToken ct) =>
        db.TelegramImports
            .Where(i => i.AccountId == account && i.Channel == channel)
            .OrderByDescending(i => i.StartedAt)
            .FirstOrDefaultAsync(ct);

    private static async Task<TelegramImportView> ViewAsync(PostsDbContext db, TelegramImport import, CancellationToken ct)
    {
        var counts = await db.TelegramImportItems.AsNoTracking()
            .Where(i => i.ImportId == import.Id)
            .GroupBy(i => i.Outcome)
            .Select(g => new { Outcome = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Outcome, g => g.Count, ct);
        var problems = await db.TelegramImportItems.AsNoTracking()
            .Where(i => i.ImportId == import.Id && i.Outcome != TelegramImportOutcome.Imported)
            .OrderByDescending(i => i.Message)
            .Take(ProblemLimit)
            .ToListAsync(ct);
        return new TelegramImportView(
            import.Id,
            import.Channel,
            Name(import.Status),
            Name(import.Source),
            import.StopReason is { } reason ? Name(reason) : null,
            import.Since,
            import.CopyMedia,
            import.IncludeReposts,
            import.ImportComments,
            import.CommentsFailure is { } notRead ? Name(notRead) : null,
            import.Progress,
            counts.GetValueOrDefault(TelegramImportOutcome.Imported),
            counts.GetValueOrDefault(TelegramImportOutcome.Skipped),
            counts.GetValueOrDefault(TelegramImportOutcome.Failed),
            import.StartedAt,
            import.FinishedAt,
            [.. problems.Select(p => new TelegramImportProblemView(
                p.Message, Name(p.Outcome), p.Reason is { } why ? Name(why) : Name(TelegramImportReason.Invalid), p.Url))]);
    }

    private static string Name<T>(T value)
        where T : struct, Enum =>
        JsonNamingPolicy.SnakeCaseLower.ConvertName(value.ToString());

    private sealed class RequestBodyLimit(long bytes) : IRequestSizeLimitMetadata
    {
        public long? MaxRequestBodySize => bytes;
    }
}
