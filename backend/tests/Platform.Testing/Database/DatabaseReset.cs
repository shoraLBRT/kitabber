using Npgsql;
using Platform.Persistence;

namespace Platform.Testing.Database;

/// <summary>
/// Empties the module tables of a test database between tests (ADR-0008). The schemas and the migration history stay,
/// so a test class keeps one database. Reference data seeded by a migration is deleted too, unless its table is listed
/// in <c>keepTables</c>. The rows are deleted, not truncated: nearly every table is empty, and TRUNCATE writes new files
/// for each of them all the same, which took 0.2 s before every test (#627).
/// </summary>
public sealed class DatabaseReset
{
    private readonly string _connectionString;
    private readonly string? _sql;

    private DatabaseReset(string connectionString, string? sql)
    {
        _connectionString = connectionString;
        _sql = sql;
    }

    /// <summary>
    /// Reads the tables of <paramref name="schemas"/> once; call it after the migrations.
    /// </summary>
    /// <param name="connectionString">The test database.</param>
    /// <param name="schemas">Module schemas to empty (<see cref="ModuleDatabase.Schema"/>).</param>
    /// <param name="keepTables">Tables to keep as they are, as <c>schema.table</c>.</param>
    public static async Task<DatabaseReset> CreateAsync(
        string connectionString, IEnumerable<string> schemas, IEnumerable<string>? keepTables = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentNullException.ThrowIfNull(schemas);
        var include = schemas.Distinct(StringComparer.Ordinal).ToArray();
        var keep = (keepTables ?? []).Select(Checked).ToArray();
        if (include.Length == 0)
        {
            return new DatabaseReset(connectionString, null);
        }

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var read = new NpgsqlCommand(
            """
            SELECT format('%I.%I', schemaname, tablename) FROM pg_tables
            WHERE schemaname = ANY (@schemas) AND tablename <> @history AND schemaname || '.' || tablename <> ALL (@keep)
            ORDER BY schemaname, tablename
            """,
            connection);
        read.Parameters.AddWithValue("schemas", include);
        read.Parameters.AddWithValue("history", ModuleDatabase.HistoryTable);
        read.Parameters.AddWithValue("keep", keep);
        var tables = new List<string>();
        await using (var reader = await read.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                tables.Add(reader.GetString(0));
            }
        }

        if (tables.Count == 0)
        {
            throw new InvalidOperationException(
                $"No tables found in {string.Join(", ", include)}: run the migrations before the reset is created.");
        }

        // One transaction. The lock waits for the writes the host has under way, as TRUNCATE does: a row they commit is
        // deleted too. The replica role leaves out the foreign keys, so the order of the tables does not matter.
        return new DatabaseReset(connectionString, $"""
            BEGIN;
            LOCK TABLE {string.Join(", ", tables)} IN ACCESS EXCLUSIVE MODE;
            SET LOCAL session_replication_role = replica;
            {string.Join('\n', tables.Select(t => $"DELETE FROM {t};"))}
            COMMIT;
            """);
    }

    /// <summary>Deletes every row of the module tables.</summary>
    public async Task ResetAsync()
    {
        if (_sql is null)
        {
            return;
        }

        // The host keeps working between tests (the outbox delivers the last test's messages and marks them sent), so the
        // reset can meet its locks in the other order: PostgreSQL then aborts one side, and the reset tries again.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var connection = new NpgsqlConnection(_connectionString);
                await connection.OpenAsync();
                await using var reset = new NpgsqlCommand(_sql, connection);
                await reset.ExecuteNonQueryAsync();
                return;
            }
            catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.DeadlockDetected && attempt < 5)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(100 * attempt));
            }
        }
    }

    private static string Checked(string table) => table.IndexOf('.', StringComparison.Ordinal) > 0
        ? table
        : throw new ArgumentException($"'{table}': give the table as schema.table.", nameof(table));
}
