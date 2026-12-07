using System.Text.Json;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Platform.Modules.Notifications.Settings;
using Platform.Modules.Notifications.Threads;

namespace Platform.Modules.Notifications.Push;

/// <summary>
/// Sends the new notifications to the browsers of their recipients (E12-06, FR-NOTIFY, ADR-0200): one push per
/// recipient, the newest of the notifications the event added that they take by push (E12-05, ADR-0212), to every browser they subscribed. The push carries only
/// <c>{"id": …}</c>: the site's service worker asks the site for the text and the address, so the push service sees
/// nothing of the content and the link is built in one place. A subscription the push service has dropped is deleted;
/// a failed delivery is not retried. It keeps no inbox: a repeated event at most sends the push again.
/// </summary>
public sealed class NotificationsArrivedPushConsumer(
    NotificationsDbContext db, IWebPushSender sender, WebPushSettings settings) : IConsumer<NotificationsArrived>
{
    public async Task Consume(ConsumeContext<NotificationsArrived> context)
    {
        var ids = context.Message.NotificationIds;
        if (!settings.Enabled || ids is null || ids.Count == 0)
        {
            return;
        }

        var ct = context.CancellationToken;
        var added = await db.Notifications.AsNoTracking()
            .Where(n => ids.Contains(n.Id))
            .Select(n => new { n.Id, n.RecipientAccountId, n.Type, n.PostId, n.CreatedAt })
            .ToListAsync(ct);
        var choices = await NotificationChoices.ReadAsync(db, added.Select(n => n.RecipientAccountId), ct);
        // A push that was retried may come after the person unsubscribed from its thread (E12-08, ADR-0214).
        var muted = await MutedThreads.ReadAsync(db, added.Select(n => (n.RecipientAccountId, n.Type, n.PostId)), ct);
        var newest = added
            .Where(n => choices.IsOn(n.RecipientAccountId, n.Type, NotificationChannel.Push)
                && !muted.Silence(n.RecipientAccountId, n.Type, n.PostId))
            .GroupBy(n => n.RecipientAccountId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(n => n.CreatedAt).ThenByDescending(n => n.Id).First().Id);
        var recipients = newest.Keys.ToList();
        var browsers = await db.PushSubscriptions
            .Where(s => recipients.Contains(s.AccountId))
            .OrderBy(s => s.CreatedAt)
            .ToListAsync(ct);
        foreach (var browser in browsers)
        {
            var payload = JsonSerializer.Serialize(new { id = newest[browser.AccountId] });
            var outcome = await sender.SendAsync(new WebPushTarget(browser.Endpoint, browser.P256dh, browser.Auth), payload, ct);
            if (outcome == WebPushOutcome.Gone)
            {
                db.PushSubscriptions.Remove(browser);
            }
        }

        await db.SaveChangesAsync(ct);
    }
}
