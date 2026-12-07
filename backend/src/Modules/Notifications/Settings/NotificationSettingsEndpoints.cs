using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Platform.Http;
using Platform.Http.Problems;
using Platform.Modules.Notifications.Mails;
using Platform.Modules.Notifications.Push;

namespace Platform.Modules.Notifications.Settings;

/// <summary>The matrix «событие × канал» of the signed-in account (E12-05, ADR-0212).</summary>
/// <param name="Channels">
/// The channels that deliver now, in the order of the columns: <c>site</c>, <c>push</c> when push is on at the site and
/// <c>mail</c> when the mails are (E12-07); a client shows no others.
/// </param>
/// <param name="Events">The rows in the order of the screen; a client leaves out a row it does not know.</param>
public sealed record NotificationSettingsView(
    IReadOnlyList<string> Channels, IReadOnlyList<NotificationEventSettingsView> Events);

/// <summary>One row of the matrix.</summary>
/// <param name="Event">
/// <c>comment_replies</c>, <c>post_comments</c>, <c>post_replies</c>, <c>mentions</c>, <c>subscription_posts</c>,
/// <c>reactions</c>, <c>reposts</c>, <c>subscribers</c>, <c>topics</c>, <c>moderation</c> or, while the mails are on,
/// <c>digest</c>.
/// </param>
/// <param name="Site">Whether it comes to the feed of the site.</param>
/// <param name="Push">Whether it comes to the person's browsers.</param>
/// <param name="Mail">Whether it comes by mail when it was not read on the site; for <c>digest</c>, every week.</param>
/// <param name="Required">The channels it cannot be turned off in; empty for most rows.</param>
/// <param name="Channels">The channels the row has a checkbox in: all of them, only <c>mail</c> for <c>digest</c>.</param>
public sealed record NotificationEventSettingsView(
    string Event, bool Site, bool Push, bool Mail, IReadOnlyList<string> Required, IReadOnlyList<string> Channels);

/// <summary>One checkbox: the others stay, so two open pages do not undo each other.</summary>
/// <param name="Event">The row, as the view names it.</param>
/// <param name="Channel"><c>site</c>, <c>push</c> or <c>mail</c>.</param>
/// <param name="Enabled">On or off.</param>
public sealed record NotificationChoiceInput(string? Event, string? Channel, bool? Enabled);

/// <summary>
/// The settings of the notifications (E12-05, FR-NOTIFY, ADR-0212): which events reach the signed-in account through
/// which channel. No one reads or changes another's.
/// </summary>
public sealed class NotificationSettingsEndpoints : IApiEndpoints
{
    public void MapV1(IEndpointRouteBuilder v1)
    {
        var own = v1.MapGroup("/notifications/me/settings").WithTags("Notifications").RequireAuthorization();
        own.MapGet("/", GetAsync)
            .Produces<NotificationSettingsView>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("GetOwnNotificationSettings")
            .WithSummary("Which events reach the signed-in account through which channel");
        own.MapPut("/", PutAsync)
            .AllowedWhileRestricted("Choosing one's own notifications is part of reading.")
            .Produces<NotificationSettingsView>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("PutOwnNotificationChoice")
            .WithSummary("Turns one event on or off in one channel for the signed-in account");
    }

    /// <summary>The problems of a choice, empty when it is valid.</summary>
    public static Dictionary<string, string[]> Problems(NotificationChoiceInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var problems = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var row = NotificationSettingsRules.ParseEvent(input.Event);
        var channel = NotificationSettingsRules.ParseChannel(input.Channel);
        if (row is null)
        {
            problems["event"] = ["Такого события в настройках нет."];
        }

        if (channel is null)
        {
            problems["channel"] = ["Канал — site, push или mail."];
        }
        else if (row is { } chosen && !NotificationSettingsRules.Has(chosen, channel.Value))
        {
            problems["channel"] = ["Подборка приходит только по почте."];
        }

        if (input.Enabled is null)
        {
            problems["enabled"] = ["Укажите, включено ли уведомление."];
        }
        else if (input.Enabled == false && row is { } r && channel is { } c && NotificationSettingsRules.IsRequired(r, c))
        {
            problems["enabled"] = ["Эти уведомления на сайте нельзя отключить."];
        }

        return problems;
    }

    private static async Task<IResult> GetAsync(
        ClaimsPrincipal user, HttpContext http, NotificationsDbContext db, WebPushSettings push, NotificationMailSettings mail, CancellationToken ct)
    {
        if (AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        http.Response.Headers.CacheControl = "private, no-store";
        return TypedResults.Ok(await ViewAsync(account, db, push, mail, ct));
    }

    private static async Task<IResult> PutAsync(
        NotificationChoiceInput input,
        ClaimsPrincipal user,
        NotificationsDbContext db,
        WebPushSettings push,
        NotificationMailSettings mail,
        TimeProvider time,
        CancellationToken ct)
    {
        if (AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        if (Problems(input) is { Count: > 0 } problems)
        {
            return ApiProblems.Validation(problems);
        }

        var row = NotificationSettingsRules.ParseEvent(input.Event)!.Value.ToString();
        var channel = NotificationSettingsRules.ParseChannel(input.Channel)!.Value.ToString();
        // One statement, so the same checkbox from two devices at once fails neither: the last one stays.
        await db.Database.ExecuteSqlAsync(
            $"""
             INSERT INTO notifications.channel_choices (account_id, event, channel, enabled, updated_at)
             VALUES ({account}, {row}, {channel}, {input.Enabled!.Value}, {time.GetUtcNow()})
             ON CONFLICT (account_id, event, channel)
             DO UPDATE SET enabled = excluded.enabled, updated_at = excluded.updated_at
             """,
            ct);
        return TypedResults.Ok(await ViewAsync(account, db, push, mail, ct));
    }

    private static async Task<NotificationSettingsView> ViewAsync(
        Guid account, NotificationsDbContext db, WebPushSettings push, NotificationMailSettings mail, CancellationToken ct)
    {
        var choices = await NotificationChoices.ReadAsync(db, [account], ct);
        // A channel that is off on the stand has no column: its checkboxes would do nothing.
        var delivering = Enum.GetValues<NotificationChannel>()
            .Where(c => c switch
            {
                NotificationChannel.Push => push.Enabled,
                NotificationChannel.Mail => mail.Enabled,
                _ => true,
            })
            .ToList();
        return new NotificationSettingsView(
            [.. delivering.Select(NotificationSettingsRules.NameOf)],
            [
                .. NotificationSettingsRules.Events.Where(row => delivering.Any(c => NotificationSettingsRules.Has(row, c))).Select(row => new NotificationEventSettingsView(
                    NotificationSettingsRules.NameOf(row),
                    choices.IsOn(account, row, NotificationChannel.Site),
                    choices.IsOn(account, row, NotificationChannel.Push),
                    choices.IsOn(account, row, NotificationChannel.Mail),
                    [
                        .. Enum.GetValues<NotificationChannel>()
                            .Where(c => NotificationSettingsRules.IsRequired(row, c))
                            .Select(NotificationSettingsRules.NameOf),
                    ],
                    [
                        .. Enum.GetValues<NotificationChannel>()
                            .Where(c => NotificationSettingsRules.Has(row, c))
                            .Select(NotificationSettingsRules.NameOf),
                    ])),
            ]);
    }

    // The account of a signed-in request: the sub claim of the access token (FR-ID-2).
    private static Guid? AccountOf(ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true
        && Guid.TryParse((user.FindFirst("sub") ?? user.FindFirst(ClaimTypes.NameIdentifier))?.Value, out var id)
            ? id
            : null;
}
