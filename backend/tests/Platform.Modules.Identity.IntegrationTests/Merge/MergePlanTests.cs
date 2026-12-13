using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Platform.Migrator;
using Platform.Modules.Identity.External;
using Platform.Modules.Identity.IntegrationTests.SignIn;
using Platform.Modules.Identity.Merge;

namespace Platform.Modules.Identity.IntegrationTests.Merge;

/// <summary>
/// The dry run of the merge (E18-06, ADR-0269) on a real database through the migrator's command: the report of a test
/// export names the matches and the conflicts, and not one row of the database changes.
/// </summary>
public sealed class MergePlanTests(IdentityApi api) : IClassFixture<IdentityApi>, IAsyncLifetime
{
    private readonly string _directory = Directory.CreateTempSubdirectory("merge-plan-").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Database => $"--ConnectionStrings:Platform={api.DatabaseConnectionString}";

    public async ValueTask InitializeAsync() => await api.ResetWithClientsAsync();

    public ValueTask DisposeAsync()
    {
        Directory.Delete(_directory, recursive: true);
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task CommandWritesTheReportOfATestExportAndChangesNothing()
    {
        var anna = await ConfirmedAsync("anna@example.com");
        await LinkAsync(anna, ExternalProviders.Yandex, "y-anna");
        var boris = await ConfirmedAsync("boris@example.com");
        await LinkAsync(boris, ExternalProviders.Vk, "vk-boris");
        var export = await WriteAsync("""
            {
              "format": "account-export/v1",
              "project": "other-project",
              "accounts": [
                { "id": "u-1", "email": "Anna@Example.com", "emailConfirmed": true,
                  "identities": [ { "provider": "google", "subject": "g-anna" } ] },
                { "id": "u-2", "email": "boris@example.com", "emailConfirmed": true,
                  "identities": [ { "provider": "yandex", "subject": "y-anna" } ] },
                { "id": "u-3", "email": "new@example.com", "emailConfirmed": true },
                { "id": "u-4", "email": "not-an-email", "emailConfirmed": true }
              ]
            }
            """);
        var before = await SnapshotAsync();
        var reportPath = Path.Combine(_directory, "report.json");
        using var error = new StringWriter();

        var exit = await MigratorApp.RunAsync(["merge-plan", export, reportPath, Database], TextWriter.Null, error);

        Assert.True(exit == 0, error.ToString());
        Assert.Contains("accounts 4: new 1, match 1, conflict 1, rejected 1", error.ToString(), StringComparison.Ordinal);
        Assert.Equal(before, await SnapshotAsync());

        using var report = JsonDocument.Parse(await File.ReadAllTextAsync(reportPath, Ct));
        var root = report.RootElement;
        Assert.Equal(MergeReport.FormatV1, root.GetProperty("format").GetString());
        Assert.Equal("other-project", root.GetProperty("project").GetString());
        Assert.DoesNotContain("@", root.GetRawText(), StringComparison.Ordinal);
        var rows = root.GetProperty("rows").EnumerateArray().ToList();
        Assert.Equal(["match", "conflict", "new", "rejected"], rows.Select(r => r.GetProperty("outcome").GetString()));
        Assert.Equal(anna, rows[0].GetProperty("accountId").GetGuid());
        Assert.Equal("google", rows[0].GetProperty("link")[0].GetString());
        var disagree = rows[1].GetProperty("issues")[0];
        Assert.Equal(MergeIssues.AccountsDisagree, disagree.GetProperty("code").GetString());
        Assert.Equal(
            new[] { anna, boris }.Order(),
            disagree.GetProperty("accounts").EnumerateArray().Select(a => a.GetGuid()).Order());
        Assert.Equal(MergeIssues.InvalidEmail, rows[3].GetProperty("issues")[0].GetProperty("code").GetString());
    }

    [Fact]
    public async Task ReportGoesToTheOutputWithoutASecondFile()
    {
        var export = await WriteAsync("""{ "format": "account-export/v1", "project": "p", "accounts": [] }""");
        using var output = new StringWriter();

        Assert.Equal(0, await MigratorApp.RunAsync(["merge-plan", export, Database], output, TextWriter.Null));

        using var report = JsonDocument.Parse(output.ToString());
        Assert.Equal(0, report.RootElement.GetProperty("summary").GetProperty("accounts").GetInt32());
    }

    [Theory]
    [InlineData("""{ "format": "account-export/v2", "project": "p", "accounts": [] }""", "Unknown format")]
    [InlineData("""{ "format": "account-export/v1", "accounts": [] }""", "project key")]
    [InlineData("""{ "format": "account-export/v1", "project": "p" }""", "no 'accounts'")]
    [InlineData("""{ "format": """, "Cannot read the export")]
    public async Task WrongExportIsRefusedWithAReason(string json, string reason)
    {
        var export = await WriteAsync(json);
        using var error = new StringWriter();

        Assert.Equal(2, await MigratorApp.RunAsync(["merge-plan", export, Database], TextWriter.Null, error));
        Assert.Contains(reason, error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task MissingFileOrNoFileIsRefused()
    {
        using var error = new StringWriter();

        Assert.Equal(2, await MigratorApp.RunAsync(
            ["merge-plan", Path.Combine(_directory, "absent.json"), Database], TextWriter.Null, error));
        Assert.Equal(2, await MigratorApp.RunAsync(["merge-plan", Database], TextWriter.Null, error));
        Assert.Contains(MergePlanCommand.Usage, error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task PlannerReadsManyAccountsInChunks()
    {
        var accounts = new List<Guid>();
        for (var i = 0; i < 3; i++)
        {
            accounts.Add(await ConfirmedAsync($"many{i}@example.com"));
        }

        var export = new AccountExport(AccountExport.FormatV1, "p",
        [
            .. Enumerable.Range(0, AccountMergePlanner.ChunkSize + 5)
                .Select(i => new ExportedAccount($"u-{i}", $"many{i}@example.com", true, null)),
        ]);

        await using var scope = api.Services.CreateAsyncScope();
        var report = await new AccountMergePlanner(scope.ServiceProvider.GetRequiredService<IdentityDbContext>(), api.Time)
            .PlanAsync(export, Ct);

        Assert.Equal(new MergeSummary(AccountMergePlanner.ChunkSize + 5, AccountMergePlanner.ChunkSize + 2, 3, 0, 0), report.Summary);
        Assert.Equal(accounts, report.Rows.Take(3).Select(r => r.AccountId!.Value));
        Assert.Equal(api.Time.GetUtcNow(), report.GeneratedAt);
    }

    private async Task<Guid> ConfirmedAsync(string email)
    {
        var account = Account.Create(api.Time);
        account.ConfirmEmail(email, Identity.Email.EmailAddresses.Normalize(email)!, api.Time.GetUtcNow());
        await api.SaveAsync<IdentityDbContext>(account);
        return account.Id;
    }

    private async Task LinkAsync(Guid account, string provider, string subject)
    {
        await using var scope = api.Services.CreateAsyncScope();
        Assert.Equal(LinkOutcome.Linked, await scope.ServiceProvider.GetRequiredService<ExternalIdentities>()
            .LinkAsync(account, provider, subject, Ct));
    }

    private async Task<string> WriteAsync(string json)
    {
        var path = Path.Combine(_directory, $"{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(path, json, Ct);
        return path;
    }

    /// <summary>
    /// Every row of every table of the database, as text: equal before and after means nothing changed. The outbox and
    /// inbox tables are left out: the running test host delivers the events of the setup in the background.
    /// </summary>
    private async Task<string> SnapshotAsync()
    {
        await using var connection = new NpgsqlConnection(api.DatabaseConnectionString);
        await connection.OpenAsync(Ct);
        var tables = new List<string>();
        await using (var list = new NpgsqlCommand(
            """
            select format('%I.%I', table_schema, table_name) from information_schema.tables
            where table_type = 'BASE TABLE' and table_schema not in ('pg_catalog', 'information_schema')
              and table_name not like 'outbox%' and table_name not like 'inbox%'
            order by 1
            """, connection))
        await using (var reader = await list.ExecuteReaderAsync(Ct))
        {
            while (await reader.ReadAsync(Ct))
            {
                tables.Add(reader.GetString(0));
            }
        }

        var snapshot = new StringBuilder();
        foreach (var table in tables)
        {
            await using var dump = new NpgsqlCommand(
                $"select coalesce(json_agg(t order by t::text)::text, '[]') from {table} t", connection);
            snapshot.Append(table).Append(' ').AppendLine((string?)await dump.ExecuteScalarAsync(Ct));
        }

        return snapshot.ToString();
    }
}
