using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;
using Platform.Http.RateLimiting;

namespace Platform.Modules.Identity.SignIn;

/// <summary>What a line of the sign-in journal records (E17-06b, ADR-0266).</summary>
public enum SignInEvent
{
    /// <summary>Signing in with the email and the password.</summary>
    Password,

    /// <summary>Signing in with a one-time code from a letter.</summary>
    Code,

    /// <summary>Signing in through an external provider (<see cref="SignInLogEntry.Provider"/>).</summary>
    External,

    /// <summary>Setting a new password with the code of a reset letter.</summary>
    PasswordReset,

    /// <summary>Changing the password with the current one.</summary>
    PasswordChange,

    /// <summary>Signing out every device but the current one («Выйти со всех устройств»).</summary>
    SignOutEverywhere,
}

/// <summary>
/// One line of the sign-in journal (E17-06b, ADR-0266): a sign-in, successful or not, a password reset or change, or a
/// sign-out of every device — when, which account (when it is known), how, whether it worked, from which network and
/// browser. It never holds an email, a password, a code or a token. Rows are only added, go with the account, and are
/// deleted after <see cref="SignInJournal.Retention"/>.
/// </summary>
public sealed class SignInLogEntry
{
    public const int NetworkMaxLength = 64;
    public const int UserAgentMaxLength = 256;

    private SignInLogEntry()
    {
    }

    /// <summary>The line's number: lines are numbered in the order they were written.</summary>
    public long Id { get; private set; }

    public DateTimeOffset At { get; private set; }

    /// <summary>The account, when the attempt names one: a wrong password to a known address does, an unknown address does not.</summary>
    public Guid? AccountId { get; private set; }

    public SignInEvent Event { get; private set; }

    /// <summary>The external provider of <see cref="SignInEvent.External"/>: <c>yandex</c>, <c>vk</c>, …</summary>
    public string? Provider { get; private set; }

    public bool Succeeded { get; private set; }

    /// <summary>The client's network as the rate limits count it (ADR-0016): an IPv4 address, or the /64 of an IPv6 one.</summary>
    public string Network { get; private set; } = string.Empty;

    /// <summary>The browser's <c>User-Agent</c>, cut to <see cref="UserAgentMaxLength"/>; null when it sent none.</summary>
    public string? UserAgent { get; private set; }

    public static SignInLogEntry Of(
        HttpContext context, Guid? accountId, SignInEvent kind, bool succeeded, string? provider, DateTimeOffset at)
    {
        var userAgent = context.Request.Headers[HeaderNames.UserAgent].ToString().Trim();
        return new SignInLogEntry
        {
            At = at,
            AccountId = accountId,
            Event = kind,
            Provider = provider,
            Succeeded = succeeded,
            Network = Cut(ClientAddress.Network(context.Connection.RemoteIpAddress), NetworkMaxLength)!,
            UserAgent = Cut(userAgent, UserAgentMaxLength),
        };
    }

    private static string? Cut(string? value, int length) => string.IsNullOrEmpty(value)
        ? null
        : value.Length <= length ? value : value[..length];
}

/// <summary>A line of the sign-in journal as the account's owner and an admin see it.</summary>
/// <param name="At">When.</param>
/// <param name="Event"><c>password</c>, <c>code</c>, <c>external</c>, <c>password_reset</c>, <c>password_change</c> or
/// <c>sign_out_everywhere</c>.</param>
/// <param name="Provider">The external provider of <c>external</c>.</param>
/// <param name="Succeeded">Whether it worked.</param>
/// <param name="Network">The client's network: an IPv4 address or an IPv6 /64.</param>
/// <param name="Device">The browser and the system read from the browser's header: «Chrome, Windows».</param>
/// <param name="UserAgent">The browser's header itself, cut short.</param>
public sealed record SignInLogView(
    DateTimeOffset At, string Event, string? Provider, bool Succeeded, string Network, string? Device, string? UserAgent);

/// <summary>
/// The sign-in journal (E17-06b, F-07, ADR-0266). The endpoints of signing in, the password and «Выйти со всех
/// устройств» write a line for each attempt; the owner reads the newest lines in the settings, an admin with
/// <c>accounts.private.view</c> reads them with the account's personal data (ADR-0174), and the hourly erasure round
/// deletes the lines older than <see cref="Retention"/>. A line that cannot be written never fails the sign-in.
/// </summary>
public sealed partial class SignInJournal(IdentityDbContext db, TimeProvider time, ILogger<SignInJournal> log)
{
    /// <summary>How long a line is kept (ADR-0266): six months.</summary>
    public static readonly TimeSpan Retention = TimeSpan.FromDays(180);

    /// <summary>The most lines one request returns.</summary>
    public const int MaxLines = 50;

    /// <summary>Writes one line for the request <paramref name="context"/>.</summary>
    public async Task RecordAsync(
        HttpContext context, Guid? accountId, SignInEvent kind, bool succeeded, string? provider = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        var entry = SignInLogEntry.Of(context, accountId, kind, succeeded, provider, time.GetUtcNow());
        db.SignInLog.Add(entry);
        try
        {
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (DbUpdateException error)
        {
            // The account went away meanwhile (its lines go with it anyway), or the database hiccuped: the person's
            // sign-in does not depend on the journal.
            db.Entry(entry).State = EntityState.Detached;
            LogRecordFailed(log, error, kind);
        }
    }

    /// <summary>The newest lines of <paramref name="accountId"/>, newest first.</summary>
    public async Task<IReadOnlyList<SignInLogView>> ListAsync(Guid accountId, int limit, CancellationToken cancellationToken)
    {
        var lines = await db.SignInLog.AsNoTracking()
            .Where(e => e.AccountId == accountId)
            .OrderByDescending(e => e.Id)
            .Take(Math.Clamp(limit, 1, MaxLines))
            .ToListAsync(cancellationToken);
        return [.. lines.Select(View)];
    }

    /// <summary>Deletes the lines older than <see cref="Retention"/>; returns how many.</summary>
    public async Task<int> PurgeAsync(CancellationToken cancellationToken)
    {
        var before = time.GetUtcNow() - Retention;
        return await db.SignInLog.Where(e => e.At < before).ExecuteDeleteAsync(cancellationToken);
    }

    /// <summary>The API name of <paramref name="kind"/>.</summary>
    public static string EventName(SignInEvent kind) => kind switch
    {
        SignInEvent.Password => "password",
        SignInEvent.Code => "code",
        SignInEvent.External => "external",
        SignInEvent.PasswordReset => "password_reset",
        SignInEvent.PasswordChange => "password_change",
        SignInEvent.SignOutEverywhere => "sign_out_everywhere",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    private static SignInLogView View(SignInLogEntry e) => new(
        e.At, EventName(e.Event), e.Provider, e.Succeeded, e.Network, DeviceNames.Describe(e.UserAgent), e.UserAgent);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A line of the sign-in journal ({Event}) could not be written")]
    private static partial void LogRecordFailed(ILogger logger, Exception error, SignInEvent @event);
}
