using Microsoft.EntityFrameworkCore;
using Platform.Modules.Identity.External;

namespace Platform.Modules.Identity.Access;

/// <summary>
/// One view of an account's personal data by an admin (E15-11, ADR-0174): who looked at whose data, when and why. Rows
/// are only added: no code path changes or removes one, the database refuses an update, and they outlive both accounts,
/// keeping identifiers and the admin's reason only — never the data that was shown.
/// </summary>
public sealed class PersonalDataView
{
    public const int ReasonMinLength = 5;
    public const int ReasonMaxLength = 500;

    private PersonalDataView()
    {
    }

    /// <summary>The line's number: lines are numbered in the order they were written.</summary>
    public long Id { get; private set; }

    public DateTimeOffset At { get; private set; }

    /// <summary>The admin who looked.</summary>
    public Guid ActorAccountId { get; private set; }

    /// <summary>The account whose data was shown.</summary>
    public Guid AccountId { get; private set; }

    /// <summary>Why the admin needed it, in their words.</summary>
    public string Reason { get; private set; } = string.Empty;

    internal static PersonalDataView Of(Guid actor, Guid accountId, string reason, DateTimeOffset at) =>
        new() { At = at, ActorAccountId = actor, AccountId = accountId, Reason = reason };
}

/// <summary>A way the account signs in, as its personal data shows it.</summary>
/// <param name="Method"><c>email</c> (a code or a password by email), or the external provider: <c>yandex</c>, <c>vk</c>, …</param>
/// <param name="Title">The method's name in Russian.</param>
/// <param name="Since">When it was linked; <c>null</c> for the email, which has no such moment.</param>
public sealed record SignInMethodView(string Method, string Title, DateTimeOffset? Since);

/// <summary>A device signed in to the account. Neither its address nor its raw browser header is kept by the platform.</summary>
public sealed record AccountDeviceView(string? Device, DateTimeOffset SignedInAt, DateTimeOffset LastActiveAt);

/// <summary>The personal data of an account (E15-11, ADR-0174), shown to an admin only by need and always recorded.</summary>
/// <param name="AccountId">The account.</param>
/// <param name="Email">The email; <c>null</c> for an account signed in only through a provider.</param>
/// <param name="EmailConfirmedAt">When the email was confirmed; <c>null</c> while it is not.</param>
/// <param name="HasPassword">Whether the account has a password.</param>
/// <param name="SignInMethods">How it signs in.</param>
/// <param name="Devices">Its signed-in devices, the most recently active first.</param>
/// <param name="SignIns">The newest lines of its sign-in journal (ADR-0266), newest first: failed attempts, password
/// changes and sign-outs of every device too.</param>
public sealed record PersonalDataResponse(
    Guid AccountId,
    string? Email,
    DateTimeOffset? EmailConfirmedAt,
    bool HasPassword,
    IReadOnlyList<SignInMethodView> SignInMethods,
    IReadOnlyList<AccountDeviceView> Devices,
    IReadOnlyList<SignIn.SignInLogView> SignIns);

/// <summary>Why the admin opens the personal data.</summary>
public sealed record PersonalDataRequest(string? Reason);

/// <summary>A line of the journal of the views of personal data.</summary>
public sealed record PersonalDataViewLine(long Id, DateTimeOffset At, Guid ActorAccountId, Guid AccountId, string Reason);

/// <summary>
/// The personal data of accounts by need (E15-11, ADR-0174): the data is read and the view is written in one save, so no
/// one sees the data without a line in the journal saying who, whose, when and why.
/// </summary>
public sealed class PersonalData(IdentityDbContext db, SignIn.SignInJournal journal, TimeProvider time)
{
    /// <summary>The most lines of the journal one request returns.</summary>
    public const int MaxLines = 200;

    /// <summary>The trimmed reason, or <c>null</c> when it is too short or too long.</summary>
    public static string? ValidReason(string? reason)
    {
        var value = reason?.Trim();
        return value is { Length: >= PersonalDataView.ReasonMinLength and <= PersonalDataView.ReasonMaxLength }
            ? value
            : null;
    }

    /// <summary>
    /// The personal data of <paramref name="accountId"/>, written to the journal as seen by <paramref name="actor"/>;
    /// <c>null</c> when there is no such account (nothing is written then).
    /// </summary>
    public async Task<PersonalDataResponse?> ViewAsync(
        Guid accountId, Guid actor, string reason, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        var account = await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null)
        {
            return null;
        }

        var external = await db.ExternalIdentities.AsNoTracking()
            .Where(i => i.AccountId == accountId)
            .OrderBy(i => i.LinkedAt)
            .Select(i => new { i.Provider, i.LinkedAt })
            .ToListAsync(cancellationToken);
        var devices = await db.AccountSessions.AsNoTracking()
            .Where(s => s.AccountId == accountId)
            .OrderByDescending(s => s.LastActiveAt)
            .Select(s => new AccountDeviceView(s.Device, s.CreatedAt, s.LastActiveAt))
            .ToListAsync(cancellationToken);
        List<SignInMethodView> methods = account.Email is null ? [] : [new("email", "Почта", null)];
        methods.AddRange(external.Select(e => new SignInMethodView(
            e.Provider, ExternalProviders.DisplayName(e.Provider), e.LinkedAt)));

        var signIns = await journal.ListAsync(accountId, SignIn.SignInJournal.MaxLines, cancellationToken);
        db.PersonalDataViews.Add(PersonalDataView.Of(actor, accountId, reason, time.GetUtcNow()));
        await db.SaveChangesAsync(cancellationToken);
        return new PersonalDataResponse(
            account.Id, account.Email, account.EmailConfirmedAt, account.PasswordHash is not null, methods, devices, signIns);
    }

    /// <summary>The newest lines of the journal, of one account or of all.</summary>
    public async Task<IReadOnlyList<PersonalDataViewLine>> ViewsAsync(
        Guid? accountId, int limit, CancellationToken cancellationToken)
    {
        var query = db.PersonalDataViews.AsNoTracking();
        if (accountId is { } id)
        {
            query = query.Where(v => v.AccountId == id);
        }

        return await query.OrderByDescending(v => v.Id)
            .Take(Math.Clamp(limit, 1, MaxLines))
            .Select(v => new PersonalDataViewLine(v.Id, v.At, v.ActorAccountId, v.AccountId, v.Reason))
            .ToListAsync(cancellationToken);
    }
}
