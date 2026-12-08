using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;
using Npgsql;
using Platform.Http;
using Platform.Http.Pagination;
using Platform.Http.Problems;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Media.Contracts;
using Platform.Realtime;

namespace Platform.Modules.Messages;

/// <summary>The other participant as a row of the list shows them: their personal blog's card (E13-02, ADR-0202).</summary>
/// <param name="AccountId">The account.</param>
/// <param name="BlogId">Their personal blog; <c>null</c> when they have none yet.</param>
/// <param name="Name">The blog's name; <c>null</c> until set.</param>
/// <param name="Nickname">The blog's short address without <c>@</c>; <c>null</c> until set.</param>
/// <param name="AvatarSources">The avatar for every screen density, narrowest first; empty without one.</param>
public sealed record DialogPeerView(
    Guid AccountId, Guid? BlogId, string? Name, string? Nickname, IReadOnlyList<ImageSource> AvatarSources);

/// <summary>The latest message of a dialog in the list (E13-02, ADR-0202).</summary>
/// <param name="Id">The message.</param>
/// <param name="SenderAccountId">Who sent it.</param>
/// <param name="Text">The start of its text: at most <see cref="DialogEndpoints.PreviewLength"/> characters.</param>
/// <param name="SentAt">When it was sent.</param>
/// <param name="Images">How many pictures it has (E13-04): the row of one without text says so.</param>
public sealed record LastMessageView(Guid Id, Guid SenderAccountId, string Text, DateTimeOffset SentAt, int Images);

/// <summary>A row of the list of dialogs (E13-02, ADR-0202).</summary>
/// <param name="Id">The dialog.</param>
/// <param name="Peer">The other participant.</param>
/// <param name="LastMessage">Its latest message.</param>
/// <param name="Unread">The messages of the other participant the caller has not read.</param>
/// <param name="LastMessageAt">When its latest message was sent: the order of the list.</param>
public sealed record DialogSummaryView(
    Guid Id, DialogPeerView Peer, LastMessageView? LastMessage, int Unread, DateTimeOffset LastMessageAt);

/// <summary>What is unread in the caller's dialogs: the counter of «Сообщения» (E13-02, ADR-0202).</summary>
/// <param name="Unread">The unread messages of all the dialogs.</param>
/// <param name="Dialogs">The dialogs with at least one of them.</param>
public sealed record UnreadDialogsView(int Unread, int Dialogs);

/// <summary>The position of a dialog in the list, latest activity first.</summary>
public sealed record DialogCursor(DateTimeOffset LastMessageAt, Guid Id);

/// <summary>A dialog as one of its participants sees it (ADR-0201).</summary>
/// <param name="Id">The dialog.</param>
/// <param name="PeerAccountId">The other participant.</param>
/// <param name="CreatedAt">When the first message made it.</param>
/// <param name="LastMessageAt">When its latest message was sent.</param>
/// <param name="Peer">The other participant as the dialog's header shows them (E13-03).</param>
/// <param name="PeerReadUpTo">
/// The other participant has read the caller's messages sent up to this moment (E13-06, ADR-0217); <c>null</c> before they
/// read any.
/// </param>
public sealed record DialogView(
    Guid Id,
    Guid PeerAccountId,
    DateTimeOffset CreatedAt,
    DateTimeOffset LastMessageAt,
    DialogPeerView Peer,
    DateTimeOffset? PeerReadUpTo);

/// <summary>
/// A picture of a message (E13-04, ADR-0215). It has no link of its own: <c>GET /dialogs/{dialogId}/images/{id}</c> gives
/// its bytes to the two participants only.
/// </summary>
/// <param name="Id">The picture.</param>
/// <param name="Width">Its width in pixels.</param>
/// <param name="Height">Its height in pixels.</param>
/// <param name="Available">Whether it can be shown; <c>false</c> for one held for a moderator, rejected or infected.</param>
/// <param name="Preview">What stands in its place until it loads (ADR-0067); <c>null</c> without one.</param>
public sealed record MessageImageView(Guid Id, int Width, int Height, bool Available, ImagePreview? Preview);

/// <summary>A message of a dialog (ADR-0201).</summary>
/// <param name="Id">The message.</param>
/// <param name="DialogId">Its dialog.</param>
/// <param name="SenderAccountId">Who sent it.</param>
/// <param name="Text">The text, lines ended by <c>\n</c>; empty only with pictures.</param>
/// <param name="SentAt">When it was sent.</param>
/// <param name="ClientId">The key the sender's page gave it (ADR-0203); <c>null</c> without one.</param>
/// <param name="Images">Its pictures in their order (E13-04, ADR-0215); empty without any.</param>
/// <param name="EditedAt">When its text was last changed (E13-05, ADR-0216); <c>null</c> if never.</param>
/// <param name="EditableUntil">Until when its sender may change the text.</param>
public sealed record MessageView(
    Guid Id,
    Guid DialogId,
    Guid SenderAccountId,
    string Text,
    DateTimeOffset SentAt,
    Guid? ClientId,
    IReadOnlyList<MessageImageView> Images,
    DateTimeOffset? EditedAt,
    DateTimeOffset EditableUntil);

/// <summary>A new message.</summary>
/// <param name="Text">From 1 to <see cref="DirectMessage.TextMaxLength"/> characters, not counting the space around it; may be empty with pictures.</param>
/// <param name="ClientId">
/// A key the page makes once per message and repeats when it sends it again after a network failure (ADR-0203): a send
/// with a key the sender already used returns that message (<c>200</c>) instead of adding another.
/// </param>
/// <param name="Images">
/// Up to <see cref="DirectMessage.MaxImages"/> pictures (E13-04, ADR-0215), in their order: the sender's own uploads of
/// <c>POST /media/private</c>, none of them in another message.
/// </param>
public sealed record MessageInput(string? Text, Guid? ClientId = null, IReadOnlyList<Guid>? Images = null);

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

    /// <summary>The problem code of a message key the sender already used in another dialog.</summary>
    public const string ClientIdReusedCode = "messages.client_id_reused";

    /// <summary>The problem code of a send repeated after its message was deleted (E13-05, ADR-0216).</summary>
    public const string DeletedCode = "messages.deleted";

    /// <summary>The problem code of a picture that is not in the caller's dialog or can no longer be shown.</summary>
    public const string ImageNotFoundCode = "messages.image_not_found";

    /// <summary>The most characters of the latest message a row of the list carries.</summary>
    public const int PreviewLength = 200;

    /// <summary>A search of the dialogs is at most this many characters (E13-07).</summary>
    public const int SearchMaxLength = 50;

    public void MapV1(IEndpointRouteBuilder v1)
    {
        var dialogs = v1.MapGroup("/dialogs").WithTags("Messages").RequireAuthorization();
        dialogs.MapGet("/", ListAsync)
            .Produces<CursorPage<DialogSummaryView>>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("ListDialogs")
            .WithSummary("The dialogs of the signed-in account, latest activity first, searched by the other person's name");
        dialogs.MapGet("/unread", GetUnreadAsync)
            .Produces<UnreadDialogsView>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("GetUnreadDialogs")
            .WithSummary("The number of the unread messages of the signed-in account and of the dialogs they are in");
        dialogs.MapPost("/{id:guid}/read", MarkReadAsync)
            .AllowedWhileRestricted("Marking a dialog read is part of reading it.")
            .Produces<UnreadDialogsView>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("MarkDialogRead")
            .WithSummary("Marks every message of a dialog read for the signed-in account and gives the unread number");
        dialogs.MapGet("/with/{accountId:guid}", GetWithAsync)
            .Produces<DialogView>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetDialogWithAccount")
            .WithSummary("The dialog of the signed-in account with another account, if a message has made it");
        dialogs.MapPost("/with/{accountId:guid}/messages", SendToAccountAsync)
            .RequiresUnrestrictedAccount(AccountWrite.Messages)
            .Produces<MessageView>(StatusCodes.Status201Created)
            .Produces<MessageView>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status410Gone)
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
            .Produces<MessageView>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status410Gone)
            .WithName("SendMessageToDialog")
            .WithSummary("Sends a message to a dialog of the signed-in account");
        dialogs.MapGet("/{id:guid}/images/{imageId:guid}", GetImageAsync)
            .Produces(StatusCodes.Status200OK, contentType: "image/webp")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetDialogImage")
            .WithSummary("The bytes of a picture of a dialog of the signed-in account");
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
        var images = input.Images ?? [];
        if (text.Length == 0 && images.Count == 0)
        {
            problems["text"] = ["The message is empty."];
        }
        else if (text.Length > DirectMessage.TextMaxLength)
        {
            problems["text"] = [$"The message is longer than {DirectMessage.TextMaxLength} characters."];
        }

        if (images.Count > DirectMessage.MaxImages)
        {
            problems["images"] = [$"A message takes at most {DirectMessage.MaxImages} pictures."];
        }
        else if (images.Distinct().Count() != images.Count)
        {
            problems["images"] = ["The same picture is attached twice."];
        }

        if (input.ClientId == Guid.Empty)
        {
            problems["clientId"] = ["The message key is empty."];
        }

        if (recipient == sender)
        {
            problems["accountId"] = ["A message cannot be sent to oneself."];
        }

        return problems;
    }

    private static async Task<IResult> GetWithAsync(
        Guid accountId, ClaimsPrincipal user, MessagesDbContext db, IBlogDirectory blogs, CancellationToken ct)
    {
        if (AccountOf(user) is not { } me)
        {
            return TypedResults.Unauthorized();
        }

        var (first, second) = Dialog.Pair(me, accountId);
        var dialog = await db.Dialogs.AsNoTracking()
            .SingleOrDefaultAsync(d => d.FirstAccountId == first && d.SecondAccountId == second, ct);
        return dialog is null ? NotFound() : TypedResults.Ok(await ViewAsync(blogs, dialog, me, ct));
    }

    private static async Task<IResult> GetAsync(
        Guid id, ClaimsPrincipal user, MessagesDbContext db, IBlogDirectory blogs, CancellationToken ct)
    {
        if (AccountOf(user) is not { } me)
        {
            return TypedResults.Unauthorized();
        }

        var dialog = await FindOwnAsync(db, id, me, ct);
        return dialog is null ? NotFound() : TypedResults.Ok(await ViewAsync(blogs, dialog, me, ct));
    }

    private static async Task<IResult> ListMessagesAsync(
        Guid id,
        [AsParameters] PageQuery query,
        ClaimsPrincipal user,
        MessagesDbContext db,
        IPrivateImages pictures,
        CancellationToken ct)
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
        var rows = await db.Messages.AsNoTracking().Include(m => m.Images)
            .Where(m => m.DialogId == id)
            .Where(m => after == null || m.SentAt < after.SentAt || (m.SentAt == after.SentAt && m.Id < after.Id))
            .OrderByDescending(m => m.SentAt).ThenByDescending(m => m.Id)
            .Take(page.FetchCount)
            .ToListAsync(ct);
        var result = page.ToPage(rows, m => new MessageCursor(m.SentAt, m.Id));
        var found = await pictures.FindAsync([.. result.Items.SelectMany(m => m.Images).Select(i => i.MediaId)], ct);
        return TypedResults.Ok(
            new CursorPage<MessageView>(result.Items.Select(m => View(m, found)).ToArray(), result.NextCursor));
    }

    private static async Task<IResult> SendToAccountAsync(
        Guid accountId,
        MessageInput input,
        ClaimsPrincipal user,
        MessagesDbContext db,
        IAccountDirectory accounts,
        MessageGate gate,
        MessageAntispam antispam,
        IPrivateImages pictures,
        TimeProvider time,
        IRealtimePublisher realtime,
        ILogger<DialogEndpoints> logger,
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
        if (await RepeatedAsync(db, pictures, me, accountId, input, ct) is { } repeated)
        {
            return repeated;
        }

        if (await gate.RefusalAsync(me, accountId, ct) is { } refusal)
        {
            return MessageGate.Problem(refusal);
        }

        if (!await CanAttachAsync(db, pictures, me, input, ct))
        {
            // A retry that raced the first try finds its pictures already sent, by that very message.
            return await RepeatedAsync(db, pictures, me, accountId, input, ct) ?? ImagesNotFound();
        }

        var limitNewDialogs = false;
        if (!await db.Dialogs.AnyAsync(d => d.FirstAccountId == first && d.SecondAccountId == second, ct))
        {
            var found = await accounts.FindAsync([accountId], ct);
            if (!found.Any(a => a.Id == accountId && a.Status == AccountStatuses.Active))
            {
                return ApiProblems.NotFound(RecipientNotFoundCode, "There is no such account to write to.");
            }

            limitNewDialogs = await antispam.LimitsNewDialogsAsync(me, ct);
        }

        return await AppendAsync(
            db, me, accountId, limitNewDialogs, input, antispam, pictures, time, realtime, logger, ct);
    }

    private static async Task<IResult> SendToDialogAsync(
        Guid id,
        MessageInput input,
        ClaimsPrincipal user,
        MessagesDbContext db,
        MessageGate gate,
        MessageAntispam antispam,
        IPrivateImages pictures,
        TimeProvider time,
        IRealtimePublisher realtime,
        ILogger<DialogEndpoints> logger,
        CancellationToken ct)
    {
        if (AccountOf(user) is not { } me)
        {
            return TypedResults.Unauthorized();
        }

        if (await FindOwnAsync(db, id, me, ct) is not { } dialog)
        {
            return NotFound();
        }

        if (Problems(me, null, input) is { Count: > 0 } problems)
        {
            return ApiProblems.Validation(problems);
        }

        if (await RepeatedAsync(db, pictures, me, dialog.PeerOf(me), input, ct) is { } repeated)
        {
            return repeated;
        }

        if (await gate.RefusalAsync(me, dialog.PeerOf(me), ct) is { } refusal)
        {
            return MessageGate.Problem(refusal);
        }

        if (!await CanAttachAsync(db, pictures, me, input, ct))
        {
            // A retry that raced the first try finds its pictures already sent, by that very message.
            return await RepeatedAsync(db, pictures, me, dialog.PeerOf(me), input, ct) ?? ImagesNotFound();
        }

        return await AppendAsync(
            db, me, dialog.PeerOf(me), limitNewDialogs: false, input, antispam, pictures, time, realtime, logger, ct);
    }

    // The answer to a send repeated with a key the sender already used (the page sends again when the answer was lost):
    // the message kept then, or a refusal when it went to someone else or was deleted since; null for a new message.
    private static async Task<IResult?> RepeatedAsync(
        MessagesDbContext db, IPrivateImages pictures, Guid sender, Guid peer, MessageInput input, CancellationToken ct)
    {
        if (input.ClientId is not { } key)
        {
            return null;
        }

        if (await db.Messages.AsNoTracking().Include(m => m.Images)
                .SingleOrDefaultAsync(m => m.SenderAccountId == sender && m.ClientId == key, ct) is not { } message)
        {
            // Asked after the message: a deletion removes it and keeps its key in one transaction.
            return await IsDeletedAsync(db, sender, key, ct) ? Deleted() : null;
        }

        var (first, second) = Dialog.Pair(sender, peer);
        var sameDialog = await db.Dialogs.AnyAsync(
            d => d.Id == message.DialogId && d.FirstAccountId == first && d.SecondAccountId == second, ct);
        return sameDialog ? TypedResults.Ok(await ViewAsync(pictures, message, ct)) : ClientIdReused();
    }

    // The sends of one account go one after another, so together they do not pass the limits of the antispam (ADR-0218);
    // the first message makes the dialog in the same transaction, and a refused one leaves nothing.
    private static async Task<IResult> AppendAsync(
        MessagesDbContext db,
        Guid sender,
        Guid recipient,
        bool limitNewDialogs,
        MessageInput input,
        MessageAntispam antispam,
        IPrivateImages pictures,
        TimeProvider time,
        IRealtimePublisher realtime,
        ILogger logger,
        CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await MessageAntispam.LockAsync(db, sender, ct);
        // A retry that waited here for the first try is that message, not one more.
        if (await RepeatedAsync(db, pictures, sender, recipient, input, ct) is { } repeated)
        {
            return repeated;
        }

        var now = time.GetUtcNow();
        var text = Normalize(input.Text ?? string.Empty);
        if (await antispam.MailingAsync(sender, recipient, text, now, ct) is { } mailing)
        {
            await transaction.RollbackAsync(ct);
            return await antispam.RefuseAsync(mailing, ct);
        }

        var (first, second) = Dialog.Pair(sender, recipient);
        var dialog = await db.Dialogs
            .SingleOrDefaultAsync(d => d.FirstAccountId == first && d.SecondAccountId == second, ct);
        if (dialog is null)
        {
            if (limitNewDialogs && await antispam.NewDialogsSpentAsync(sender, now, ct))
            {
                return MessageAntispam.TooManyNewDialogs();
            }

            dialog = new Dialog
            {
                Id = Guid.CreateVersion7(now),
                FirstAccountId = first,
                SecondAccountId = second,
                CreatedAt = now,
                StartedByAccountId = sender,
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

        var id = Guid.CreateVersion7(now);
        var message = new DirectMessage
        {
            Id = id,
            DialogId = dialog.Id,
            SenderAccountId = sender,
            Text = text,
            SentAt = now,
            ClientId = input.ClientId,
            Images = [.. (input.Images ?? []).Select((image, i) => new MessageImage { MediaId = image, MessageId = id, Position = i })],
        };
        db.Messages.Add(message);
        if (dialog.LastMessageAt < now)
        {
            dialog.LastMessageAt = now;
        }

        // Who writes has seen the dialog: nothing before their own message stays unread for them.
        dialog.MarkRead(sender, now);

        try
        {
            await db.SaveChangesAsync(ct);
            // A slow retry may come here after the first try was kept and then deleted: the row it would have collided
            // with is gone, but its key is kept by then.
            if (input.ClientId is { } key && await IsDeletedAsync(db, sender, key, ct))
            {
                return Deleted();
            }

            await antispam.RecordAsync(sender, recipient, text, now, ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: MessagesDbContext.ImageKey,
        })
        {
            // Another message took the picture at the same moment.
            return ImagesNotFound();
        }
        catch (DbUpdateException e) when (input.ClientId is not null && e.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
        })
        {
            // The same message was sent twice at once (a retry raced the first try): the first one stands.
            await transaction.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            return await RepeatedAsync(db, pictures, sender, dialog.PeerOf(sender), input, ct) ?? ClientIdReused();
        }

        var view = await ViewAsync(pictures, message, ct);
        await MessageEvents.PublishSentAsync(realtime, logger, dialog, view, ct);
        return TypedResults.Created($"/api/v1/dialogs/{dialog.Id:D}/messages", view);
    }

    /// <summary>The start of a message's text as a row of the list shows it.</summary>
    public static string Preview(string text) => text.Length <= PreviewLength ? text : text[..PreviewLength];

    /// <summary>
    /// The search text as it is matched (E13-07): inner spaces collapsed, the <c>@</c> of a nickname dropped; <c>null</c>
    /// when nothing is left and the whole list is shown.
    /// </summary>
    public static string? NormalizeSearch(string? text)
    {
        var words = (text ?? "").Trim().TrimStart('@').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return words.Length == 0 ? null : string.Join(' ', words);
    }

    private static async Task<IResult> ListAsync(
        string? q,
        [AsParameters] PageQuery query,
        ClaimsPrincipal user,
        MessagesDbContext db,
        IBlogDirectory blogs,
        CancellationToken ct)
    {
        if (AccountOf(user) is not { } me)
        {
            return TypedResults.Unauthorized();
        }

        var search = NormalizeSearch(q);
        if (search?.Length > SearchMaxLength)
        {
            return ApiProblems.Validation(
                new Dictionary<string, string[]> { ["q"] = [$"Поиск — не длиннее {SearchMaxLength} символов."] });
        }

        var page = query.ToRequest<DialogCursor>();
        var after = page.After;
        var own = db.Dialogs.AsNoTracking().Where(d => d.FirstAccountId == me || d.SecondAccountId == me);
        if (search is not null)
        {
            // The names are in the Blogs module: it picks among the people of all the account's own dialogs, not of one page,
            // and the dialogs with them are then paged as ever. A person has no dialog with themselves, so a match on either
            // side is a match of the other person.
            var people = await own.Select(d => d.FirstAccountId == me ? d.SecondAccountId : d.FirstAccountId).ToListAsync(ct);
            var found = await blogs.MatchPeopleAsync(people, search, ct);
            own = own.Where(d => found.Contains(d.FirstAccountId) || found.Contains(d.SecondAccountId));
        }

        var rows = await own
            .Where(d => after == null
                || d.LastMessageAt < after.LastMessageAt
                || (d.LastMessageAt == after.LastMessageAt && d.Id < after.Id))
            .OrderByDescending(d => d.LastMessageAt).ThenByDescending(d => d.Id)
            .Take(page.FetchCount)
            .ToListAsync(ct);
        var result = page.ToPage(rows, d => new DialogCursor(d.LastMessageAt, d.Id));
        var ids = result.Items.Select(d => d.Id).ToArray();

        var last = await db.Messages.AsNoTracking()
            .Where(m => ids.Contains(m.DialogId))
            .GroupBy(m => m.DialogId)
            .Select(g => g.OrderByDescending(m => m.SentAt).ThenByDescending(m => m.Id).First())
            .ToDictionaryAsync(m => m.DialogId, ct);
        var lastIds = last.Values.Select(m => m.Id).ToArray();
        var images = await db.Images.AsNoTracking()
            .Where(i => lastIds.Contains(i.MessageId))
            .GroupBy(i => i.MessageId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var unread = await UnreadOf(db, me)
            .Where(m => ids.Contains(m.DialogId))
            .GroupBy(m => m.DialogId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var peers = result.Items.Select(d => d.PeerOf(me)).Distinct().ToArray();
        var cards = await PeerCardsAsync(blogs, peers, ct);

        var items = result.Items.Select(d => new DialogSummaryView(
                d.Id,
                Peer(d.PeerOf(me), cards),
                last.TryGetValue(d.Id, out var m)
                    ? new LastMessageView(m.Id, m.SenderAccountId, Preview(m.Text), m.SentAt, images.GetValueOrDefault(m.Id))
                    : null,
                unread.GetValueOrDefault(d.Id),
                d.LastMessageAt))
            .ToArray();
        return TypedResults.Ok(new CursorPage<DialogSummaryView>(items, result.NextCursor));
    }

    private static async Task<IResult> GetUnreadAsync(
        ClaimsPrincipal user, HttpContext http, MessagesDbContext db, CancellationToken ct)
    {
        if (AccountOf(user) is not { } me)
        {
            return TypedResults.Unauthorized();
        }

        http.Response.Headers.CacheControl = "private, no-store";
        return TypedResults.Ok(await UnreadSummaryAsync(db, me, ct));
    }

    private static async Task<IResult> MarkReadAsync(
        Guid id,
        ClaimsPrincipal user,
        MessagesDbContext db,
        IRealtimePublisher realtime,
        ILogger<DialogEndpoints> logger,
        CancellationToken ct)
    {
        if (AccountOf(user) is not { } me)
        {
            return TypedResults.Unauthorized();
        }

        if (await FindOwnAsync(db, id, me, ct) is null)
        {
            return NotFound();
        }

        // Under the dialog's lock: of two marks at once (two tabs, two messages in a row) the earlier one would otherwise
        // be written last and take the mark back.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await MessageActionEndpoints.LockAsync(db, id, ct);
        var dialog = await db.Dialogs.SingleAsync(d => d.Id == id, ct);
        var moved = dialog.MarkRead(me, dialog.LastMessageAt);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        if (moved)
        {
            await MessageEvents.PublishReadByPeerAsync(
                realtime, logger, dialog.PeerOf(me), new MessagesReadEvent(id, dialog.LastMessageAt), ct);
        }

        var unread = await UnreadSummaryAsync(db, me, ct);
        // The account's other tabs update their counter (ADR-0203).
        await MessageEvents.PublishReadAsync(
            realtime, logger, me, new DialogReadEvent(dialog.Id, unread.Unread, unread.Dialogs), ct);
        return TypedResults.Ok(unread);
    }

    // The messages of the other participants that came after the account's read mark, in all its dialogs.
    private static IQueryable<DirectMessage> UnreadOf(MessagesDbContext db, Guid me) =>
        from m in db.Messages
        join d in db.Dialogs on m.DialogId equals d.Id
        where m.SenderAccountId != me
            && ((d.FirstAccountId == me && (d.FirstReadUpTo == null || m.SentAt > d.FirstReadUpTo))
                || (d.SecondAccountId == me && (d.SecondReadUpTo == null || m.SentAt > d.SecondReadUpTo)))
        select m;

    private static async Task<UnreadDialogsView> UnreadSummaryAsync(MessagesDbContext db, Guid me, CancellationToken ct)
    {
        var counts = await UnreadOf(db, me).AsNoTracking()
            .GroupBy(m => m.DialogId)
            .Select(g => g.Count())
            .ToListAsync(ct);
        return new UnreadDialogsView(counts.Sum(), counts.Count);
    }

    private static DialogPeerView Peer(Guid account, Dictionary<Guid, BlogCard> cards) =>
        cards.TryGetValue(account, out var card)
            ? new DialogPeerView(account, card.Id, card.Name, card.Nickname, card.AvatarSources)
            : new DialogPeerView(account, null, null, null, []);

    internal static Task<Dialog?> FindOwnAsync(MessagesDbContext db, Guid id, Guid me, CancellationToken ct) =>
        db.Dialogs.AsNoTracking()
            .SingleOrDefaultAsync(d => d.Id == id && (d.FirstAccountId == me || d.SecondAccountId == me), ct);

    // The personal blogs' cards of these accounts, by account.
    private static async Task<Dictionary<Guid, BlogCard>> PeerCardsAsync(
        IBlogDirectory blogs, Guid[] accounts, CancellationToken ct) =>
        (await blogs.CardsAsync([], accounts, ct))
            .Where(c => c.Kind == BlogKind.Personal && c.OwnerAccountId is not null)
            .GroupBy(c => c.OwnerAccountId!.Value)
            .ToDictionary(g => g.Key, g => g.First());

    private static async Task<DialogView> ViewAsync(IBlogDirectory blogs, Dialog dialog, Guid me, CancellationToken ct)
    {
        var peer = dialog.PeerOf(me);
        var cards = await PeerCardsAsync(blogs, [peer], ct);
        return new(dialog.Id, peer, dialog.CreatedAt, dialog.LastMessageAt, Peer(peer, cards), dialog.ReadUpToOf(peer));
    }

    // The bytes of a picture for a participant of its dialog (ADR-0215); anyone else gets the same 404 as for a picture
    // that does not exist. The browser may keep the bytes but asks again before every showing (no-cache with a tag), so
    // after signing out, or once the picture is removed, the kept copy is not shown; shared caches keep nothing.
    private static async Task<IResult> GetImageAsync(
        Guid id,
        Guid imageId,
        ClaimsPrincipal user,
        HttpContext http,
        MessagesDbContext db,
        IPrivateImages pictures,
        CancellationToken ct)
    {
        var headers = http.Response.Headers;
        headers.CacheControl = "private, no-cache";
        if (AccountOf(user) is not { } me)
        {
            return TypedResults.Unauthorized();
        }

        var readable = await FindOwnAsync(db, id, me, ct) is not null
            && await db.Images.AnyAsync(
                i => i.MediaId == imageId && db.Messages.Any(m => m.Id == i.MessageId && m.DialogId == id), ct);
        if (!readable || await pictures.OpenAsync(imageId, ct) is not { } picture)
        {
            return ApiProblems.NotFound(ImageNotFoundCode, "There is no such picture in the dialogs of the signed-in account.");
        }

        headers.XContentTypeOptions = "nosniff";
        headers.ContentSecurityPolicy = "sandbox; default-src 'none'";
        headers["Cross-Origin-Resource-Policy"] = "same-origin";
        return TypedResults.Stream(
            picture.Content, picture.ContentType, entityTag: new EntityTagHeaderValue($"\"{imageId:N}\""));
    }

    // Every picture is the sender's own private upload, not refused by a check, and in no message yet.
    private static async Task<bool> CanAttachAsync(
        MessagesDbContext db, IPrivateImages pictures, Guid sender, MessageInput input, CancellationToken ct)
    {
        if (input.Images is not { Count: > 0 } ids)
        {
            return true;
        }

        var found = await pictures.FindAsync(ids, ct);
        return ids.All(id => found.TryGetValue(id, out var image)
                && image.OwnerAccountId == sender
                && image.State != PrivateImageState.Removed)
            && !await db.Images.AnyAsync(i => ids.Contains(i.MediaId), ct);
    }

    // One answer for a missing picture, another account's and one already sent: it tells nothing of other people's files.
    private static IResult ImagesNotFound() => ApiProblems.Validation(new Dictionary<string, string[]>
    {
        ["images"] = ["There is no such picture among the sender's unsent uploads for a message."],
    });

    internal static async Task<MessageView> ViewAsync(IPrivateImages pictures, DirectMessage message, CancellationToken ct) =>
        View(message, await pictures.FindAsync([.. message.Images.Select(i => i.MediaId)], ct));

    private static MessageView View(DirectMessage message, IReadOnlyDictionary<Guid, PrivateImage> pictures) => new(
        message.Id,
        message.DialogId,
        message.SenderAccountId,
        message.Text,
        message.SentAt,
        message.ClientId,
        [.. message.Images.OrderBy(i => i.Position).Select(i => pictures.TryGetValue(i.MediaId, out var p)
            ? new MessageImageView(i.MediaId, p.Width, p.Height, p.State == PrivateImageState.Shown, p.Preview)
            : new MessageImageView(i.MediaId, 1, 1, false, null))],
        message.EditedAt,
        message.EditableUntil);

    private static Task<bool> IsDeletedAsync(MessagesDbContext db, Guid sender, Guid key, CancellationToken ct) =>
        db.DeletedKeys.AnyAsync(k => k.SenderAccountId == sender && k.ClientId == key, ct);

    private static IResult Deleted() =>
        ApiProblems.Problem(StatusCodes.Status410Gone, DeletedCode, "Gone", "The message sent with this key was deleted.");

    private static IResult ClientIdReused() =>
        ApiProblems.Conflict(ClientIdReusedCode, "This message key was already used for another message.");

    internal static IResult NotFound() =>
        ApiProblems.NotFound(DialogNotFoundCode, "There is no such dialog of the signed-in account.");

    // The account of a signed-in request: the sub claim of the access token (FR-ID-2).
    internal static Guid? AccountOf(ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true
        && Guid.TryParse((user.FindFirst("sub") ?? user.FindFirst(ClaimTypes.NameIdentifier))?.Value, out var id)
            ? id
            : null;
}
