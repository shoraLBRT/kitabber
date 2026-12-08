using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Platform.Http;
using Platform.Http.Problems;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Media.Contracts;
using Platform.Realtime;

namespace Platform.Modules.Messages;

/// <summary>The new text of a message.</summary>
/// <param name="Text">
/// At most <see cref="DirectMessage.TextMaxLength"/> characters, not counting the space around it; may be empty only when
/// the message has pictures, which stay as they are.
/// </param>
public sealed record MessageEditInput(string? Text);

/// <summary>
/// What the sender does with a message already sent (E13-05, FR-MSG, ADR-0216): changes its text for
/// <see cref="DirectMessage.EditWindow"/>, or deletes it for both participants at any time. Changing is a way to write, so
/// it needs all that sending does (no ban, a recipient who lets the sender in); deleting one's own words needs only the
/// dialog. Deleting removes the row: no text, time or picture of it stays, only the key that stops a late retry.
/// </summary>
public sealed class MessageActionEndpoints : IApiEndpoints
{
    /// <summary>The problem code of a message that is not in the dialog (any more).</summary>
    public const string MessageNotFoundCode = "messages.message_not_found";

    /// <summary>The problem code of the other participant's message.</summary>
    public const string NotAuthorCode = "messages.not_author";

    /// <summary>The problem code of a change that came too late.</summary>
    public const string EditClosedCode = "messages.edit_closed";

    public void MapV1(IEndpointRouteBuilder v1)
    {
        var messages = v1.MapGroup("/dialogs/{id:guid}/messages").WithTags("Messages").RequireAuthorization();
        messages.MapPatch("/{messageId:guid}", EditAsync)
            .RequiresUnrestrictedAccount(AccountWrite.Messages)
            .Produces<MessageView>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("EditMessage")
            .WithSummary("Changes the text of the signed-in account's own message while the time to change it lasts");
        messages.MapDelete("/{messageId:guid}", DeleteAsync)
            .AllowedWhileRestricted("Deleting one's own message cleans up.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("DeleteMessage")
            .WithSummary("Deletes the signed-in account's own message for both participants, for good");
    }

    private static async Task<IResult> EditAsync(
        Guid id,
        Guid messageId,
        MessageEditInput input,
        ClaimsPrincipal user,
        MessagesDbContext db,
        MessageGate gate,
        MessageAntispam antispam,
        IPrivateImages pictures,
        TimeProvider time,
        IRealtimePublisher realtime,
        ILogger<MessageActionEndpoints> logger,
        CancellationToken ct)
    {
        if (DialogEndpoints.AccountOf(user) is not { } me)
        {
            return TypedResults.Unauthorized();
        }

        if (await DialogEndpoints.FindOwnAsync(db, id, me, ct) is not { } dialog)
        {
            return DialogEndpoints.NotFound();
        }

        var found = await db.Messages.AsNoTracking().Include(m => m.Images)
            .SingleOrDefaultAsync(m => m.Id == messageId && m.DialogId == id, ct);
        if (Refusal(found, me) is { } refused)
        {
            return refused;
        }

        // The pictures of a message never change, so the same rules as for a new one hold with those it has.
        var asNew = new MessageInput(input.Text, null, [.. found!.Images.Select(i => i.MediaId)]);
        if (DialogEndpoints.Problems(me, null, asNew) is { Count: > 0 } problems)
        {
            return ApiProblems.Validation(problems);
        }

        if (time.GetUtcNow() >= found.EditableUntil)
        {
            return ApiProblems.Forbidden(EditClosedCode, "The time to change this message is over.");
        }

        if (await gate.RefusalAsync(me, dialog.PeerOf(me), ct) is { } refusal)
        {
            return MessageGate.Problem(refusal);
        }

        var text = DialogEndpoints.Normalize(input.Text ?? string.Empty);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await MessageAntispam.LockAsync(db, me, ct);
        await LockAsync(db, id, ct);
        // Read again under the lock: the message may have been deleted or changed in another tab meanwhile.
        var message = await db.Messages.Include(m => m.Images)
            .SingleOrDefaultAsync(m => m.Id == messageId && m.DialogId == id, ct);
        if (message is null)
        {
            return MessageNotFound();
        }

        var changed = message.Text != text;
        if (changed)
        {
            // A change is counted as a send (ADR-0218): otherwise a harmless message would be changed into the mailing.
            var now = time.GetUtcNow();
            if (await antispam.MailingAsync(me, dialog.PeerOf(me), text, now, ct) is { } mailing)
            {
                await transaction.RollbackAsync(ct);
                return await antispam.RefuseAsync(mailing, ct);
            }

            message.Edit(text, now);
            await db.SaveChangesAsync(ct);
            await antispam.RecordAsync(me, dialog.PeerOf(me), text, now, ct);
        }

        await transaction.CommitAsync(ct);
        var view = await DialogEndpoints.ViewAsync(pictures, message, ct);
        if (changed)
        {
            await MessageEvents.PublishEditedAsync(realtime, logger, dialog, view, ct);
        }

        return TypedResults.Ok(view);
    }

    private static async Task<IResult> DeleteAsync(
        Guid id,
        Guid messageId,
        ClaimsPrincipal user,
        MessagesDbContext db,
        IRealtimePublisher realtime,
        ILogger<MessageActionEndpoints> logger,
        CancellationToken ct)
    {
        if (DialogEndpoints.AccountOf(user) is not { } me)
        {
            return TypedResults.Unauthorized();
        }

        if (await DialogEndpoints.FindOwnAsync(db, id, me, ct) is null)
        {
            return DialogEndpoints.NotFound();
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockAsync(db, id, ct);
        var message = await db.Messages.SingleOrDefaultAsync(m => m.Id == messageId && m.DialogId == id, ct);
        if (Refusal(message, me) is { } refused)
        {
            return refused;
        }

        if (message!.ClientId is { } key)
        {
            db.DeletedKeys.Add(new DeletedMessageKey { SenderAccountId = me, ClientId = key });
        }

        // The rows of its pictures go with it (cascade): they stop opening at once (ADR-0215).
        db.Messages.Remove(message);
        // The dialog falls back to its place by the latest message left, or by its beginning when none is.
        var dialog = await db.Dialogs.SingleAsync(d => d.Id == id, ct);
        var latest = await db.Messages
            .Where(m => m.DialogId == id && m.Id != messageId)
            .MaxAsync(m => (DateTimeOffset?)m.SentAt, ct);
        dialog.LastMessageAt = latest ?? dialog.CreatedAt;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        await MessageEvents.PublishDeletedAsync(realtime, logger, dialog, messageId, ct);
        return TypedResults.NoContent();
    }

    // The changes of one dialog's messages go one after another; a new message waits too, so its time is not overwritten
    // by a deletion that has not seen it.
    internal static Task<int> LockAsync(MessagesDbContext db, Guid dialog, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"SELECT 1 FROM messages.dialogs WHERE id = {dialog} FOR UPDATE", ct);

    private static IResult? Refusal(DirectMessage? message, Guid me) =>
        message is null ? MessageNotFound()
        : message.SenderAccountId != me ? ApiProblems.Forbidden(NotAuthorCode, "Only its sender changes or deletes a message.")
        : null;

    private static IResult MessageNotFound() =>
        ApiProblems.NotFound(MessageNotFoundCode, "There is no such message in this dialog.");
}
