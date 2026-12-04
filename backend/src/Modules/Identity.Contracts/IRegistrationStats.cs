namespace Platform.Modules.Identity.Contracts;

/// <summary>
/// The registrations for the platform's metrics in the admin panel (E15-14, ADR-0199): the Identity module counts them
/// over its own tables until the metrics move to the analytics database. No account or personal data leaves the module.
/// </summary>
public interface IRegistrationStats
{
    /// <summary>
    /// The accounts made from <paramref name="since"/> (inclusive) to <paramref name="until"/> (exclusive), by their UTC day;
    /// a day without registrations is missing in the result. A registration by email still waiting for its confirmation
    /// counts too: the account is made when the form is sent.
    /// </summary>
    Task<IReadOnlyDictionary<DateOnly, int>> ByDayAsync(
        DateTimeOffset since, DateTimeOffset until, CancellationToken cancellationToken);
}
