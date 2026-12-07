using System.Globalization;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Platform.Mail;
using Platform.Messaging;
using Platform.Modules.Identity.Contracts;

namespace Platform.Modules.Notifications.Mails;

/// <summary>
/// The one way a letter of this module goes out (E12-07, ADR-0213): rendered here and put into the module's outbox for the
/// Identity module, which finds the address. It leaves with the caller's commit, so the marks that stop a repeat and the
/// letter are saved together or not at all. Every letter carries the address of the settings and the signed link
/// that unsubscribes from its list without a sign-in (E12-08, ADR-0214), in the text and in the headers.
/// </summary>
public sealed class NotificationLetters(
    NotificationsDbContext db,
    IModuleOutbox<NotificationsDbContext> outbox,
    MailTemplateRenderer renderer,
    NotificationMailSettings settings,
    UnsubscribeTokens tokens)
{
    private static readonly CultureInfo _culture = CultureInfo.GetCultureInfo(MailTemplateRenderer.DefaultCulture);

    /// <summary>The full address of a path of the site.</summary>
    public string Url(string path) => settings.SiteUrl + path;

    /// <summary>Puts the letter into the outbox; the caller saves.</summary>
    public Task SendAsync(
        Guid account,
        string template,
        MailList list,
        Dictionary<string, string> values,
        Dictionary<string, IReadOnlyList<IReadOnlyDictionary<string, string>>> lists,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(values);
        var unsubscribe = Url($"{NotificationMailText.UnsubscribePath}?token={tokens.Sign(account, list)}");
        values["settings_url"] = Url(NotificationMailText.SettingsPath);
        values["unsubscribe_url"] = unsubscribe;
        var letter = renderer.Render(template, _culture, values, lists);
        return outbox.Publish(
            new SendAccountEmail(NewId.NextGuid(), account, template, letter.Subject, letter.Text, letter.Html, unsubscribe), ct);
    }

    /// <summary>
    /// Takes the lock of the account's letters until the end of the transaction; <c>false</c> when another instance of the
    /// workers has it. What was read before the lock is read again under it.
    /// </summary>
    public Task<bool> TryLockAsync(Guid account, CancellationToken ct)
    {
        var key = $"notification-mail:{account:N}";
        return db.Database
            .SqlQuery<bool>($"SELECT pg_try_advisory_xact_lock(hashtextextended({key}, 0)) AS \"Value\"")
            .SingleAsync(ct);
    }

    /// <summary>The state of the account's letters, tracked; a new one is added.</summary>
    public async Task<MailState> StateAsync(Guid account, CancellationToken ct)
    {
        if (await db.MailStates.SingleOrDefaultAsync(s => s.AccountId == account, ct) is { } state)
        {
            return state;
        }

        var added = new MailState { AccountId = account };
        db.MailStates.Add(added);
        return added;
    }
}
