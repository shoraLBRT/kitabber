using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Platform.Mail;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Identity.SignIn;
using Platform.Persistence;

namespace Platform.Modules.Identity.Email;

/// <summary><see cref="IAccountMail"/> over the schema <c>identity</c> (E12-07, ADR-0213).</summary>
internal sealed class AccountMail(IdentityDbContext db) : IAccountMail
{
    public async Task<IReadOnlySet<Guid>> ReachableAsync(
        IReadOnlyCollection<Guid> accountIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(accountIds);
        return accountIds.Count == 0
            ? new HashSet<Guid>()
            : (await Reachable(db).Where(a => accountIds.Contains(a.Id)).Select(a => a.Id).ToListAsync(cancellationToken))
            .ToHashSet();
    }

    /// <summary>The accounts a letter of another module may go to.</summary>
    internal static IQueryable<Account> Reachable(IdentityDbContext db) =>
        db.Accounts.AsNoTracking().Where(a => a.Email != null && a.EmailConfirmedAt != null
            && a.FrozenAt == null && a.DeletionRequestedAt == null);
}

/// <summary>
/// Delivers the letters other modules write to an account (E12-07, ADR-0213): the address is read here, at the moment of
/// delivery, and never enters the queue. Like <see cref="SendEmailConsumer"/>, a failed delivery throws and the bus
/// retries it with the same Message-ID.
/// </summary>
public sealed partial class SendAccountEmailConsumer(
    IdentityDbContext db, IEmailSender sender, ILogger<SendAccountEmailConsumer> logger) : IConsumer<SendAccountEmail>
{
    public async Task Consume(ConsumeContext<SendAccountEmail> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var letter = context.Message;
        var address = await AccountMail.Reachable(db).Where(a => a.Id == letter.AccountId).Select(a => a.Email)
            .SingleOrDefaultAsync(context.CancellationToken);
        if (address is null)
        {
            LogNoAddress(logger, letter.Template, letter.Id);
            return;
        }

        await sender.SendAsync(
            new SendEmail(
                letter.Id, letter.Template, address, letter.Subject, letter.TextBody, letter.HtmlBody, letter.UnsubscribeUrl),
            context.CancellationToken);
        LogSent(logger, letter.Template, letter.Id);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Email {Template} {EmailId} sent to an account")]
    private static partial void LogSent(ILogger logger, string template, Guid emailId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Email {Template} {EmailId} dropped: its account takes no mail now")]
    private static partial void LogNoAddress(ILogger logger, string template, Guid emailId);
}

/// <summary>
/// What the workers host needs of the Identity module (E12-07, ADR-0213): its database and the delivery of letters to
/// accounts. The provider, the sign-in and everything else stay in the API host.
/// </summary>
public static class IdentityWorkers
{
    /// <summary>The connection string is the one the Blogs module already checks there.</summary>
    public static IServiceCollection AddIdentityWorkers(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleDbContext<IdentityDbContext>(
            configuration.GetConnectionString(IdentitySettings.ConnectionStringName)!);
        services.AddScoped<IAccountMail, AccountMail>();
        return services;
    }

    public static IBusRegistrationConfigurator AddIdentityConsumers(this IBusRegistrationConfigurator bus)
    {
        ArgumentNullException.ThrowIfNull(bus);
        bus.AddConsumer<SendAccountEmailConsumer>();
        return bus;
    }
}
