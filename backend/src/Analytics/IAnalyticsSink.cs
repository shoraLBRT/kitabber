namespace Platform.Analytics;

/// <summary>The analytics database as the delivery sees it (ADR-0234): ClickHouse, or memory as its fake.</summary>
public interface IAnalyticsSink
{
    /// <summary>
    /// Writes <paramref name="rows"/>, JSON objects with the columns of the stream's table, in one insert. Repeating it
    /// with the same <paramref name="token"/> and rows adds nothing, so an insert whose answer was lost is sent again.
    /// </summary>
    /// <exception cref="AnalyticsRejectedException">The database will never take these rows: they do not fit the table.</exception>
    Task InsertAsync(AnalyticsStreamDefinition stream, string token, IReadOnlyList<string> rows, CancellationToken cancellationToken);
}

/// <summary>The rows themselves are wrong, so sending them again is useless; any other failure is worth a retry.</summary>
public sealed class AnalyticsRejectedException : Exception
{
    public AnalyticsRejectedException()
    {
    }

    public AnalyticsRejectedException(string message)
        : base(message)
    {
    }

    public AnalyticsRejectedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>The fake of the analytics database for tests: the rows stay in memory, an insert is taken once by its token.</summary>
public sealed class InMemoryAnalyticsSink : IAnalyticsSink
{
    private readonly Lock _lock = new();
    private readonly HashSet<string> _tokens = new(StringComparer.Ordinal);
    private readonly List<(string Stream, string Row)> _rows = [];

    /// <summary>The rows of <paramref name="stream"/> taken so far.</summary>
    public IReadOnlyList<string> Rows(AnalyticsStreamDefinition stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        lock (_lock)
        {
            return [.. _rows.Where(r => r.Stream == stream.Name).Select(r => r.Row)];
        }
    }

    public Task InsertAsync(
        AnalyticsStreamDefinition stream, string token, IReadOnlyList<string> rows, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        lock (_lock)
        {
            if (_tokens.Add(token))
            {
                _rows.AddRange(rows.Select(row => (stream.Name, row)));
            }
        }

        return Task.CompletedTask;
    }
}
