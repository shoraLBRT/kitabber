namespace Platform.Modules.Notifications.Mails;

/// <summary>When the notification mails and the weekly digest go out (E12-07, ADR-0213); every number is a proposal.</summary>
public static class NotificationMailRules
{
    /// <summary>How long a notification waits: read on the site meanwhile, it is not mailed.</summary>
    public static readonly TimeSpan Delay = TimeSpan.FromMinutes(15);

    /// <summary>
    /// The least time between two instant mails to one person: what happens meanwhile comes as one letter, so a busy
    /// thread sends at most eight a day.
    /// </summary>
    public static readonly TimeSpan Gap = TimeSpan.FromHours(3);

    /// <summary>A notification that waited longer (the workers or the mail were down) is news no more and is dropped.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(2);

    /// <summary>The most rows of one letter; the rest are counted.</summary>
    public const int MaxRows = 10;

    /// <summary>The digest: Saturday, 10:00 in Moscow, which has had no daylight saving time since 2014.</summary>
    public const DayOfWeek DigestDay = DayOfWeek.Saturday;

    public static readonly TimeSpan DigestTime = TimeSpan.FromHours(10);

    public static readonly TimeSpan DigestOffset = TimeSpan.FromHours(3);

    /// <summary>The posts of a digest are those published within this time before it.</summary>
    public static readonly TimeSpan DigestPeriod = TimeSpan.FromDays(7);

    /// <summary>How late a digest may go out after a stop of the workers; later it is skipped until the next week.</summary>
    public static readonly TimeSpan DigestWindow = TimeSpan.FromHours(24);

    public const int DigestMaxPosts = 7;

    /// <summary>With fewer posts there is nothing to gather: no letter that week.</summary>
    public const int DigestMinPosts = 3;

    /// <summary>The moment of the digest that may go out at <paramref name="now"/>; <c>null</c> outside its window.</summary>
    public static DateTimeOffset? DigestDue(DateTimeOffset now)
    {
        var local = now.ToOffset(DigestOffset);
        var day = local.Date.AddDays(-(((int)local.DayOfWeek - (int)DigestDay + 7) % 7));
        var at = new DateTimeOffset(day + DigestTime, DigestOffset);
        if (at > now)
        {
            at -= TimeSpan.FromDays(7);
        }

        return now - at < DigestWindow ? at.ToUniversalTime() : null;
    }
}
