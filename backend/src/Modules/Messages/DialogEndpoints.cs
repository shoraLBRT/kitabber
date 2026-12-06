using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Platform.Http;
using Platform.Http.Pagination;
using Platform.Http.Problems;
using Platform.Modules.Identity.Contracts;

namespace Platform.Modules.Messages;

/// <summary>A dialog as one of its participants sees it (ADR-0201).</summary>
/// <param name="Id">The dialog.</param>
/// <param name="PeerAccountId">The other participant.</param>
/// <param name="CreatedAt">When the first message made it.</param>
/// <param name="LastMessageAt">When its latest message was sent.</param>
public sealed record DialogView(Guid Id, Guid PeerAccountId, DateTimeOffset CreatedAt, DateTimeOffset LastMessageAt);

/// <summary>A message of a dialog (ADR-0201).</summary>
/// <param name="Id">The message.</param>
/// <param name="DialogId">Its dialog.</param>
/// <param name="SenderAccountId">Who sent it.</param>
/// <param name="Text">The text, lines ended by <c>\n</c>.</param>
/// <param name="SentAt">When it was sent.</param>
public sealed record MessageView(Guid Id, Guid DialogId, Guid SenderAccountId, string Text, DateTimeOffset SentAt);

/// <summary>A new message.</summary>
/// <param name="Text">From 1 to <see cref="DirectMessage.TextMaxLength"/> characters, not counting the space around it.</param>
public sealed record MessageInput(string? Text);

/// <summary>The position of a message in its dialog, newest first.</summary>
public sealed record MessageCursor(DateTimeOffset SentAt, Guid Id);

/// <summary>
/// The private dialogs (E13-01, FR-MSG, ADR-0201). The first message to an account makes the dialog of the pair
/// (<c>POST /dialogs/with/{accountId}/messages</c>); later ones may be sent the same way or to the dialog by its id. The
/// messages are read newest first by cursor. A dialog exists only for its two participants: for anyone else it is
/// <c>404 messages.dialog_not_found</c>, as if there were none.
/// </summary>
public sealed class DialogEndpoints : IApiEndpoints
{
    /// <summary>The problem code of a dialog that does not exist or is not the caller's.</summary>
    public const string DialogNotFoundCode = "messages.dialog_not_found";

    /// <summary>The problem code of a recipient that is not an active account.</summary>
    public const string RecipientNotFoundCode = "messages.recipient_not_found";

    public void MapV1(IEndpointRouteBuilder v1)
    {
        var dialogs = v1.MapGroup("/dialogs").WithTags("Messages").RequireAuthorization();
        dialogs.MapGet("/with/{accountId:guid}", GetWithAsync)
            .Produces<DialogView>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetDialogWithAccount")
            .WithSummary("The dialog of the signed-in account with another account, if a message has made it");
        dialogs.MapPost("/with/{accountId:guid}/messages", SendToAccountAsync)
            .RequiresUnrestrictedAccount(AccountWrite.Messages)
            .Produces<MessageView>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("SendMessageToAccount")
            .WithSummary("Sends a message to an account, making the dialog of the pair with the first one");
        dialogs.MapGet("/{id:guid}", GetAsync)
            .Produces<DialogView>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetDialog")
            .WithSummary("A dialog of the signed-in account");
        dialogs.MapGet("/{id:guid}/messages", ListMessagesAsync)
            .Produces<CursorPage<MessageView>>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("ListDialogMessages")
            .WithSummary("The messages of a dialog of the signed-in account, newest first, by cursor");
        dialogs.MapPost("/{id:guid}/messages", SendToDialogAsync)
            .RequiresUnrestrictedAccount(AccountWrite.Messages)
            .Produces<MessageView>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("SendMessageToDialog")
            .WithSummary("Sends a message to a dialog of the signed-in account");
    }

    /// <summary>The text as it is kept: lines ended by <c>\n</c>, no space around it.</summary>
    public static string Normalize(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Trim();

    /// <summary>What is wrong with a new message from <paramref name="sender"/> to <paramref name="recipient"/>, by field.</summary>
    public static Dictionary<string, string[]> Problems(Guid sender, Guid? recipient, MessageInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var problems = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var text = Normalize(input.Text ?? string.Empty);
        if (text.Length == 0)
        {
            problems["text"] = ["The message is empty."];
        }
        else if (text.Length > DirectMessage.TextMaxLength)
        {
            problems["text"] = [$"The message is longer than {DirectMessage.TextMaxLength} characters."];
        }

        if (recipient == sender)
        {
            problems["accountId"] = ["A message cannot be sent to oneself."];
        }

        return problems;
    }

    private static async Task<IResult> GetWithAsync(
        Guid accountId, ClaimsPrincipal user, MessagesDbContext db, CancellationToken ct)
    {
        if (AccountOf(user) is not { } me)
        {
            return TypedResults.Unauthorized();
        }

        var (first, second) = Dialog.Pair(me, accountId);
        var dialog = await db.Dialogs.AsNoTracking()
            .SingleOrDefaultAsync(d => d.FirstAccountId == first && d.SecondAccountId == second, ct);
        return dialog is null ? NotFound() : TypedResults.Ok(View(dialog, me));
    }

    private static async Task<IResult> GetAsync(Guid id, ClaimsPrincipal user, MessagesDbContext db, CancellationToken ct)
    {
        if (AccountOf(user) is not { } me)
        {
            return TypedResults.Unauthorized();
        }

        var dialog = await FindOwnAsync(db, id, me, ct);
        return dialog is null ? NotFound() : TypedResults.Ok(View(dialog, me));
    }

    private static async Task<IResult> ListMessagesAsync(
        Guid id, [AsParameters] PageQuery query, ClaimsPrincipal user, MessagesDbContext db, CancellationToken ct)
    {
        if (AccountOf(user) is not { } me)
        {
            return TypedResults.Unauthorized();
        }

        var page = query.ToRequest<MessageCursor>();
        if (await FindOwnAsync(db, id, me, ct) is null)
        {
            return NotFound();
        }

        var after = page.After;
        var rows = await db.Messages.AsNoTracking()
            .Where(m => m.DialogId == id)
            .Where(m => after == null || m.SentAt < after.SentAt || (m.SentAt == after.SentAt && m.Id < after.Id))
            .OrderByDescending(m => m.SentAt).ThenByDescending(m => m.Id)
            .Take(page.FetchCount)
            .ToListAsync(ct);
        var result = page.ToPage(rows, m => new MessageCursor(m.SentAt, m.Id));
        return TypedResults.Ok(new CursorPage<MessageView>(result.Items.Select(View).ToArray(), result.NextCursor));
    }

    private static async Task<IResult> SendToAccountAsync(
        Guid accountId,
        MessageInput input,
        ClaimsPrincipal user,
        MessagesDbContext db,
        IAccountDirectory accounts,
        TimeProvider time,
        CancellationToken ct)
    {
        if (AccountOf(user) is not { } me)
        {
            return TypedResults.Unauthorized();
        }

        if (Problems(me, accountId, input) is { Count: > 0 } problems)
        {
            return ApiProblems.Validation(problems);
        }

        var (first, second) = Dialog.Pair(me, accountId);
        var dialog = await db.Dialogs
            .SingleOrDefaultAsync(d => d.FirstAccountId == first && d.SecondAccountId == second, ct);
        if (dialog is null)
        {
            var found = await accounts.FindAsync([accountId], ct);
            if (!found.Any(a => a.Id == accountId && a.Status == AccountStatuses.Active))
            {
                return ApiProblems.NotFound(RecipientNotFoundCode, "There is no such account to write to.");
            }

            var now = time.GetUtcNow();
            dialog = new Dialog
            {
                Id = Guid.CreateVersion7(now),
                FirstAccountId = first,
                SecondAccountId = second,
                CreatedAt = now,
                LastMessageAt = now,
            };
            db.Dialogs.Add(dialog);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException e) when (e.InnerException is PostgresException
            {
                SqlState: PostgresErrorCodes.UniqueViolation,
            })
            {
                // Both wrote first at the same moment: the other message made the dialog; this one goes into it.
                db.ChangeTracker.Clear();
                dialog = await db.Dialogs
                    .SingleAsync(d => d.FirstAccountId == first && d.SecondAccountId == second, ct);
            }
        }

        return await AppendAsync(db, dialog, me, input, time, ct);
    }

    private static async Task<IResult> SendToDialogAsync(
        Guid id, MessageInput input, ClaimsPrincipal user, MessagesDbContext db, TimeProvider time, CancellationToken ct)
    {
        if (AccountOf(user) is not { } me)
        {
            return TypedResults.Unauthorized();
        }

        var dialog = await db.Dialogs.SingleOrDefaultAsync(d => d.Id == id, ct);
        if (dialog is null || !dialog.HasParticipant(me))
        {
            return NotFound();
        }

        if (Problems(me, null, input) is { Count: > 0 } problems)
        {
            return ApiProblems.Validation(problems);
        }

        return await AppendAsync(db, dialog, me, input, time, ct);
    }

    private static async Task<IResult> AppendAsync(
        MessagesDbContext db, Dialog dialog, Guid sender, MessageInput input, TimeProvider time, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var message = new DirectMessage
        {
            Id = Guid.CreateVersion7(now),
            DialogId = dialog.Id,
            SenderAccountId = sender,
            Text = Normalize(input.Text!),
            SentAt = now,
        };
        db.Messages.Add(message);
        if (dialog.LastMessageAt < now)
        {
            dialog.LastMessageAt = now;
        }

        await db.SaveChangesAsync(ct);
        return TypedResults.Created($"/api/v1/dialogs/{dialog.Id:D}/messages", View(message));
    }

    private static Task<Dialog?> FindOwnAsync(MessagesDbContext db, Guid id, Guid me, CancellationToken ct) =>
        db.Dialogs.AsNoTracking()
            .SingleOrDefaultAsync(d => d.Id == id && (d.FirstAccountId == me || d.SecondAccountId == me), ct);

    private static DialogView View(Dialog dialog, Guid me) =>
        new(dialog.Id, dialog.PeerOf(me), dialog.CreatedAt, dialog.LastMessageAt);

    private static MessageView View(DirectMessage message) =>
        new(message.Id, message.DialogId, message.SenderAccountId, message.Text, message.SentAt);

    private static IResult NotFound() =>
        ApiProblems.NotFound(DialogNotFoundCode, "There is no such dialog of the signed-in account.");

    // The account of a signed-in request: the sub claim of the access token (FR-ID-2).
    private static Guid? AccountOf(ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true
        && Guid.TryParse((user.FindFirst("sub") ?? user.FindFirst(ClaimTypes.NameIdentifier))?.Value, out var id)
            ? id
            : null;
}
