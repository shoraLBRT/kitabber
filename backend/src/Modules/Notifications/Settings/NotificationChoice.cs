using Microsoft.EntityFrameworkCore;

namespace Platform.Modules.Notifications.Settings;

/// <summary>
/// One checkbox the person touched (E12-05, ADR-0212): an event in a channel, on or off. A checkbox never touched has no
/// row and stands at <see cref="NotificationSettingsRules.Default"/>.
/// </summary>
public sealed class NotificationChoice
{
    public Guid AccountId { get; init; }

    public NotificationEvent Event { get; init; }

    public NotificationChannel Channel { get; init; }

    public bool Enabled { get; init; }

    public DateTimeOffset UpdatedAt { get; init; }
}

/// <summary>What the accounts asked about have chosen, with the defaults for the rest.</summary>
public sealed class NotificationChoices
{
    private readonly Dictionary<(Guid Account, NotificationEvent Event, NotificationChannel Channel), bool> _chosen;

    public NotificationChoices(IEnumerable<NotificationChoice> chosen) =>
        _chosen = chosen.ToDictionary(c => (c.AccountId, c.Event, c.Channel), c => c.Enabled);

    /// <summary>
    /// The choices of the accounts, in one query. A channel that sends (push now, mail in E12-07) asks here at the moment
    /// of sending.
    /// </summary>
    public static async Task<NotificationChoices> ReadAsync(
        NotificationsDbContext db, IEnumerable<Guid> accounts, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var asked = accounts.Distinct().ToList();
        return new NotificationChoices(asked.Count == 0
            ? []
            : await db.Choices.AsNoTracking().Where(c => asked.Contains(c.AccountId)).ToListAsync(ct));
    }

    /// <summary>Whether the account takes notifications of the type through the channel.</summary>
    public bool IsOn(Guid account, NotificationType type, NotificationChannel channel) =>
        IsOn(account, NotificationSettingsRules.EventOf(type), channel);

    public bool IsOn(Guid account, NotificationEvent row, NotificationChannel channel) =>
        NotificationSettingsRules.IsRequired(row, channel)
        || (_chosen.TryGetValue((account, row, channel), out var enabled)
            ? enabled
            : NotificationSettingsRules.Default(row, channel));
}
