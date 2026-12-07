using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Platform.Http;
using Platform.Http.Problems;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Notifications.Settings;

namespace Platform.Modules.Notifications.Mails;

/// <summary>A token of an unsubscribe link, or of its undo. In the body, so that it is in no log of addresses.</summary>
/// <param name="Token">The token as the link or the answer gave it.</param>
public sealed record UnsubscribeInput(string? Token);

/// <summary>What the link unsubscribes from (E12-08, ADR-0214).</summary>
/// <param name="List"><c>notifications</c> — every letter about notifications — or <c>digest</c>.</param>
/// <param name="Subscribed">Whether any letter of the list is still on.</param>
public sealed record UnsubscribeLinkView(string List, bool Subscribed);

/// <summary>An unsubscription done.</summary>
/// <param name="List"><c>notifications</c> or <c>digest</c>.</param>
/// <param name="Undo">
/// The token that undoes it within an hour; <c>null</c> when nothing was on, so there is nothing to bring back.
/// </param>
public sealed record UnsubscribedView(string List, string? Undo);

/// <summary>
/// Unsubscribing by the link of a letter, without a sign-in (E12-08, FR-NOTIFY, ADR-0214). The signed token is the whole
/// right: no cookie is read, so there is no request to forge. Only the mail of the token's list is turned off; the site, push
/// and the other list stay. Reading the link changes nothing: mail scanners open links.
/// </summary>
public sealed class UnsubscribeEndpoints : IApiEndpoints
{
    public const string InvalidLinkCode = "notifications.unsubscribe_link_invalid";

    private const string _reason = "Choosing one's own letters is part of reading, and the link needs no account.";

    public void MapV1(IEndpointRouteBuilder v1)
    {
        var links = v1.MapGroup("/notifications/unsubscribe").WithTags("Notifications").AllowAnonymous();
        links.MapPost("/check", CheckAsync)
            .AllowedWhileRestricted(_reason)
            .Produces<UnsubscribeLinkView>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("CheckUnsubscribeLink")
            .WithSummary("What the unsubscribe link of a letter turns off; changes nothing");
        links.MapPost("/", UnsubscribeAsync)
            .AllowedWhileRestricted(_reason)
            .Produces<UnsubscribedView>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("UnsubscribeByLink")
            .WithSummary("Turns off the letters the unsubscribe link of a letter names, without a sign-in");
        links.MapPost("/undo", UndoAsync)
            .AllowedWhileRestricted(_reason)
            .Produces<UnsubscribeLinkView>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("UndoUnsubscribeByLink")
            .WithSummary("Turns back on what an unsubscription by a link turned off, within an hour of it");
    }

    private static async Task<IResult> CheckAsync(
        UnsubscribeInput input, HttpContext http, UnsubscribeTokens tokens, NotificationsDbContext db, CancellationToken ct)
    {
        if (tokens.Read(input.Token) is not var (account, list))
        {
            return ApiProblems.NotFound(InvalidLinkCode);
        }

        http.Response.Headers.CacheControl = "private, no-store";
        return TypedResults.Ok(new UnsubscribeLinkView(MailLists.NameOf(list), (await OnAsync(db, account, list, ct)).Count > 0));
    }

    private static async Task<IResult> UnsubscribeAsync(
        UnsubscribeInput input,
        UnsubscribeTokens tokens,
        NotificationsDbContext db,
        IAccountDirectory accounts,
        TimeProvider time,
        CancellationToken ct)
    {
        if (tokens.Read(input.Token) is not var (account, list))
        {
            return ApiProblems.NotFound(InvalidLinkCode);
        }

        // Whole microseconds, as PostgreSQL keeps them: the undo finds its rows by this moment.
        var now = time.GetUtcNow();
        now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
        var on = (await OnAsync(db, account, list, ct)).Select(e => e.ToString()).ToArray();
        // An erased account gets no letters and leaves no rows behind (ADR-0180).
        if (on.Length == 0 || (await accounts.FindAsync([account], ct)).Count == 0)
        {
            return TypedResults.Ok(new UnsubscribedView(MailLists.NameOf(list), null));
        }

        // Only what is on: what the person had turned off themselves keeps its moment, and the undo leaves it off.
        var changed = await db.Database.ExecuteSqlAsync(
            $"""
             INSERT INTO notifications.channel_choices AS c (account_id, event, channel, enabled, updated_at)
             SELECT {account}, e, {nameof(NotificationChannel.Mail)}, false, {now} FROM unnest({on}) AS e
             ON CONFLICT (account_id, event, channel)
             DO UPDATE SET enabled = false, updated_at = excluded.updated_at WHERE c.enabled
             """,
            ct);
        return TypedResults.Ok(new UnsubscribedView(
            MailLists.NameOf(list), changed > 0 ? tokens.SignUndo(account, list, now) : null));
    }

    private static async Task<IResult> UndoAsync(
        UnsubscribeInput input, UnsubscribeTokens tokens, NotificationsDbContext db, TimeProvider time, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        if (tokens.ReadUndo(input.Token, now) is not var (account, list, at))
        {
            return ApiProblems.NotFound(InvalidLinkCode);
        }

        var events = MailLists.EventsOf(list).ToList();
        // A checkbox the person touched since has another moment and stays as they left it.
        await db.Choices
            .Where(c => c.AccountId == account && c.Channel == NotificationChannel.Mail && events.Contains(c.Event)
                && !c.Enabled && c.UpdatedAt == at)
            .ExecuteUpdateAsync(set => set.SetProperty(c => c.Enabled, true).SetProperty(c => c.UpdatedAt, now), ct);
        return TypedResults.Ok(new UnsubscribeLinkView(MailLists.NameOf(list), (await OnAsync(db, account, list, ct)).Count > 0));
    }

    private static async Task<List<NotificationEvent>> OnAsync(
        NotificationsDbContext db, Guid account, MailList list, CancellationToken ct)
    {
        var choices = await NotificationChoices.ReadAsync(db, [account], ct);
        return [.. MailLists.EventsOf(list).Where(e => choices.IsOn(account, e, NotificationChannel.Mail))];
    }
}
