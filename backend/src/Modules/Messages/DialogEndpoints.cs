using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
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
public sealed record LastMessageView(Guid Id, Guid SenderAccountId, string Text, DateTimeOffset SentAt);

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
public sealed record DialogView(
    Guid Id, Guid PeerAccountId, DateTimeOffset CreatedAt, DateTimeOffset LastMessageAt, DialogPeerView Peer);

/// <summary>A message of a dialog (ADR-0201).</summary>
/// <param name="Id">The message.</param>
/// <param name="DialogId">Its dialog.</param>
/// <param name="SenderAccountId">Who sent it.</param>
/// <param name="Text">The text, lines ended by <c>\n</c>.</param>
/// <param name="SentAt">When it was sent.</param>
/// <param name="ClientId">The key the sender's page gave it (ADR-0203); <c>null</c> without one.</param>
public sealed record MessageView(
    Guid Id, Guid DialogId, Guid SenderAccountId, string Text, DateTimeOffset SentAt, Guid? ClientId);

/// <summary>A new message.</summary>
/// <param name="Text">From 1 to <see cref="DirectMessage.TextMaxLength"/> characters, not counting the space around it.</param>
/// <param name="ClientId">
/// A key the page makes once per message and repeats when it sends it again after a network failure (ADR-0203): a send
/// with a key the sender already used returns that message (<c>200</c>) instead of adding another.
/// </param>
public sealed record MessageInput(string? Text, Guid? ClientId = null);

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

    /// <summary>The most characters of the latest message a row of the list carries.</summary>
    public const int PreviewLength = 200;

    public void MapV1(IEndpointRouteBuilder v1)
    {
        var dialogs = v1.MapGroup("/dialogs").WithTags("Messages").RequireAuthorization();
        dialogs.MapGet("/", ListAsync)
            .Produces<CursorPage<DialogSummaryView>>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("ListDialogs")
            .WithSummary("The dialogs of the signed-in account, latest activity first, with the last message and unread");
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
        MessageGate gate,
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
        if (await RepeatedAsync(db, me, input, ct) is { } repeated)
        {
            return repeated.DialogId == (await db.Dialogs.AsNoTracking()
                .Where(d => d.FirstAccountId == first && d.SecondAccountId == second)
                .Select(d => (Guid?)d.Id)
                .SingleOrDefaultAsync(ct))
                ? TypedResults.Ok(View(repeated))
                : ClientIdReused();
        }

        if (await gate.RefusalAsync(me, accountId, ct) is { } refusal)
        {
            return MessageGate.Problem(refusal);
        }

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

        return await AppendAsync(db, dialog, me, input, time, realtime, logger, ct);
    }

    private static async Task<IResult> SendToDialogAsync(
        Guid id,
        MessageInput input,
        ClaimsPrincipal user,
        MessagesDbContext db,
        MessageGate gate,
        TimeProvider time,
        IRealtimePublisher realtime,
        ILogger<DialogEndpoints> logger,
        CancellationToken ct)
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

        if (await RepeatedAsync(db, me, input, ct) is { } repeated)
        {
            return repeated.DialogId == dialog.Id ? TypedResults.Ok(View(repeated)) : ClientIdReused();
        }

        if (await gate.RefusalAsync(me, dialog.PeerOf(me), ct) is { } refusal)
        {
            return MessageGate.Problem(refusal);
        }

        return await AppendAsync(db, dialog, me, input, time, realtime, logger, ct);
    }

    // The message the sender already sent with this key, if any: the page sends it again when the answer was lost.
    private static Task<DirectMessage?> RepeatedAsync(
        MessagesDbContext db, Guid sender, MessageInput input, CancellationToken ct) =>
        input.ClientId is { } key
            ? db.Messages.AsNoTracking().SingleOrDefaultAsync(m => m.SenderAccountId == sender && m.ClientId == key, ct)
            : Task.FromResult<DirectMessage?>(null);

    private static async Task<IResult> AppendAsync(
        MessagesDbContext db,
        Dialog dialog,
        Guid sender,
        MessageInput input,
        TimeProvider time,
        IRealtimePublisher realtime,
        ILogger logger,
        CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var message = new DirectMessage
        {
            Id = Guid.CreateVersion7(now),
            DialogId = dialog.Id,
            SenderAccountId = sender,
            Text = Normalize(input.Text!),
            SentAt = now,
            ClientId = input.ClientId,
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
        }
        catch (DbUpdateException e) when (input.ClientId is not null && e.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
        })
        {
            // The same message was sent twice at once (a retry raced the first try): the first one stands.
            db.ChangeTracker.Clear();
            return await RepeatedAsync(db, sender, input, ct) is { } first && first.DialogId == dialog.Id
                ? TypedResults.Ok(View(first))
                : ClientIdReused();
        }

        var view = View(message);
        await MessageEvents.PublishSentAsync(realtime, logger, dialog, view, ct);
        return TypedResults.Created($"/api/v1/dialogs/{dialog.Id:D}/messages", view);
    }

    /// <summary>The start of a message's text as a row of the list shows it.</summary>
    public static string Preview(string text) => text.Length <= PreviewLength ? text : text[..PreviewLength];

    private static async Task<IResult> ListAsync(
        [AsParameters] PageQuery query, ClaimsPrincipal user, MessagesDbContext db, IBlogDirectory blogs, CancellationToken ct)
    {
        if (AccountOf(user) is not { } me)
        {
            return TypedResults.Unauthorized();
        }

        var page = query.ToRequest<DialogCursor>();
        var after = page.After;
        var rows = await db.Dialogs.AsNoTracking()
            .Where(d => d.FirstAccountId == me || d.SecondAccountId == me)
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
                last.TryGetValue(d.Id, out var m) ? new LastMessageView(m.Id, m.SenderAccountId, Preview(m.Text), m.SentAt) : null,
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

        var dialog = await db.Dialogs.SingleOrDefaultAsync(d => d.Id == id, ct);
        if (dialog is null || !dialog.HasParticipant(me))
        {
            return NotFound();
        }

        dialog.MarkRead(me, dialog.LastMessageAt);
        await db.SaveChangesAsync(ct);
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

    private static Task<Dialog?> FindOwnAsync(MessagesDbContext db, Guid id, Guid me, CancellationToken ct) =>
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
        return new(dialog.Id, peer, dialog.CreatedAt, dialog.LastMessageAt, Peer(peer, cards));
    }

    private static MessageView View(DirectMessage message) =>
        new(message.Id, message.DialogId, message.SenderAccountId, message.Text, message.SentAt, message.ClientId);

    private static IResult ClientIdReused() =>
        ApiProblems.Conflict(ClientIdReusedCode, "This message key was already used for another message.");

    private static IResult NotFound() =>
        ApiProblems.NotFound(DialogNotFoundCode, "There is no such dialog of the signed-in account.");

    // The account of a signed-in request: the sub claim of the access token (FR-ID-2).
    private static Guid? AccountOf(ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true
        && Guid.TryParse((user.FindFirst("sub") ?? user.FindFirst(ClaimTypes.NameIdentifier))?.Value, out var id)
            ? id
            : null;
}
