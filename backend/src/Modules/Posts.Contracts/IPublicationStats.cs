namespace Platform.Modules.Posts.Contracts;

/// <summary>
/// The publications for the platform's metrics in the admin panel (E15-14, ADR-0199): the Posts module counts them over
/// its own tables until the metrics move to the analytics database.
/// </summary>
public interface IPublicationStats
{
    /// <summary>
    /// The posts first published from <paramref name="since"/> (inclusive) to <paramref name="until"/> (exclusive), by the UTC
    /// day of their first publication, whatever became of them since — unpublished or deleted; a post erased for good is
    /// not counted. A day without publications is missing in the result.
    /// </summary>
    Task<IReadOnlyDictionary<DateOnly, int>> ByDayAsync(
        DateTimeOffset since, DateTimeOffset until, CancellationToken cancellationToken);
}
