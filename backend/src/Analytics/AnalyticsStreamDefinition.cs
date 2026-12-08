namespace Platform.Analytics;

/// <summary>
/// One kind of events and the table of the analytics database that keeps them (ADR-0234). The module that owns the
/// events declares the stream, gives it to the workers as a singleton and appends to it through
/// <see cref="IAnalyticsEvents"/>.
/// </summary>
/// <param name="Name">The name of the stream: its buffer and the tag of its metrics.</param>
/// <param name="Table">The table the rows go to; a plain identifier, it becomes part of the statement.</param>
/// <param name="Schema">
/// The statements that bring the table to its current shape, run in order before the first insert of a process. Every
/// one must be repeatable (<c>CREATE TABLE IF NOT EXISTS</c>, <c>ALTER TABLE … ADD COLUMN IF NOT EXISTS</c>): a change
/// is a new statement at the end, never an edit of an old one.
/// </param>
public sealed record AnalyticsStreamDefinition(string Name, string Table, IReadOnlyList<string> Schema)
{
    /// <summary>The name of the stream's buffer in <c>IWriteBuffer</c>.</summary>
    public string Buffer => "analytics-" + Name;
}
