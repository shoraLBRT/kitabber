using Npgsql;
using Platform.Migrator;
using Platform.Testing.Containers;

namespace Platform.Persistence.IntegrationTests;

/// <summary>The databases of the test hosts are copies of one migrated template (#627, ADR-0008).</summary>
public sealed class MigratedDatabaseTests(PostgresFixture postgres)
{
    [Fact]
    public async Task CopiesTakenAtOnceHaveEveryMigrationAndDoNotShareData()
    {
        var copies = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => postgres.CreateMigratedDatabaseAsync()));

        Assert.Equal(copies.Length, copies.Distinct(StringComparer.Ordinal).Count());
        foreach (var copy in copies)
        {
            using var output = new StringWriter();
            Assert.Equal(0, await MigratorApp.RunAsync(["status", $"--ConnectionStrings:Platform={copy}"], output, output));
            var modules = output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(postgres.TemplateContexts.Count, modules.Length);
            Assert.All(modules, module => Assert.EndsWith(" applied, 0 pending", module, StringComparison.Ordinal));
        }

        await ExecuteAsync(copies[0], "CREATE TABLE public.only_here (id int)");
        Assert.Equal(true, await ExecuteAsync(copies[0], "SELECT to_regclass('public.only_here') IS NOT NULL"));
        Assert.Equal(false, await ExecuteAsync(copies[1], "SELECT to_regclass('public.only_here') IS NOT NULL"));
        Assert.Equal(false, await ExecuteAsync(
            await postgres.CreateMigratedDatabaseAsync(), "SELECT to_regclass('public.only_here') IS NOT NULL"));
    }

    private static async Task<object?> ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(TestContext.Current.CancellationToken);
    }
}
