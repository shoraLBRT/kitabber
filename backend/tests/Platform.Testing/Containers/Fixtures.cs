using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Platform.Migrator;
using Platform.Persistence;
using StackExchange.Redis;
using Testcontainers.PostgreSql;
using Testcontainers.RabbitMq;
using Testcontainers.Redis;

namespace Platform.Testing.Containers;

public sealed class RabbitMqFixture : ContainerFixture<RabbitMqContainer>
{
    protected override string ImageName => "rabbitmq";

    /// <summary><c>amqp://user:password@host:port/</c> of the broker.</summary>
    public string ConnectionString => Container.GetConnectionString();

    protected override RabbitMqContainer Build(string image) => new RabbitMqBuilder(image).Build();
}

public sealed class RedisFixture : ContainerFixture<RedisContainer>
{
    /// <summary>
    /// The numbered databases the test server starts with (<c>--databases</c>): Redis has only 16 by default, too few
    /// for a test assembly with a database per test class (issue #474, ADR-0008). Database 0 stays for
    /// <see cref="ConnectionString"/>.
    /// </summary>
    public const int DatabaseCount = 256;

    private int _lastDatabase;

    protected override string ImageName => "redis";

    /// <summary>The server, database 0: shared by every test that uses it.</summary>
    public string ConnectionString => Container.GetConnectionString();

    /// <summary>
    /// A numbered database of its own (1 to <see cref="DatabaseCount"/> − 1), so a test class can empty it with
    /// <see cref="FlushAsync"/> without touching the others. One per test class, not per test.
    /// </summary>
    public string CreateDatabase()
    {
        var server = ConnectionString;
        var number = Interlocked.Increment(ref _lastDatabase);
        if (number >= DatabaseCount)
        {
            throw new InvalidOperationException(
                $"All {DatabaseCount - 1} Redis test databases are taken: share one per test class, not per test.");
        }

        return $"{server},defaultDatabase={number},allowAdmin=true";
    }

    /// <summary>Removes every key of the database a <see cref="CreateDatabase"/> connection string points to.</summary>
    public static async Task FlushAsync(string connectionString)
    {
        var options = ConfigurationOptions.Parse(connectionString);
        await using var redis = await ConnectionMultiplexer.ConnectAsync(options);
        var server = redis.GetServer(redis.GetEndPoints()[0]);
        await server.FlushDatabaseAsync(options.DefaultDatabase ?? 0);
    }

    protected override RedisContainer Build(string image) =>
        new RedisBuilder(image).WithCommand("redis-server", "--databases", $"{DatabaseCount}").Build();
}

/// <summary>
/// PostgreSQL shared by the tests of an assembly; each test class works in a database of its own (ADR-0008). Every
/// database gets its own Npgsql pool, and a pool keeps idle connections for 300 s by default, long after the class that
/// opened them has finished: with two dozen test hosts in one assembly that went past the 100 connections of a default
/// server ("53300: sorry, too many clients already"). So the test databases close idle connections within seconds, and
/// the server allows more connections than the default.
/// </summary>
public sealed class PostgresFixture : ContainerFixture<PostgreSqlContainer>
{
    /// <summary>The connection limit of the test server.</summary>
    public const int MaxConnections = 500;

    private readonly SemaphoreSlim _templateGate = new(1, 1);
    private string? _template;

    /// <summary>The module contexts whose migrations a <see cref="CreateMigratedDatabaseAsync"/> database already has.</summary>
    public IReadOnlySet<Type> TemplateContexts { get; private set; } = new HashSet<Type>();

    protected override string ImageName => "postgres";

    /// <summary>Creates a new empty database and returns its connection string.</summary>
    public async Task<string> CreateDatabaseAsync()
    {
        var name = $"test_{Guid.NewGuid():N}";
        await ExecuteAsync($"CREATE DATABASE {name}");
        return ConnectionStringTo(name);
    }

    /// <summary>
    /// Creates a new database with the migrations of every platform module (<see cref="ModuleCatalog"/>) applied and
    /// returns its connection string. They run once per container, into a template the databases are copied from: a
    /// copy takes a fraction of the time of the migrations, which used to run again for every test class (#627).
    /// </summary>
    public async Task<string> CreateMigratedDatabaseAsync()
    {
        var template = await TemplateAsync();
        var name = $"test_{Guid.NewGuid():N}";
        await ExecuteAsync($"CREATE DATABASE {name} TEMPLATE {template}");
        return ConnectionStringTo(name);
    }

    protected override PostgreSqlContainer Build(string image) => new PostgreSqlBuilder(image)
        .WithCommand("-c", $"max_connections={MaxConnections}")
        .Build();

    private async Task<string> TemplateAsync()
    {
        await _templateGate.WaitAsync();
        try
        {
            if (_template is null)
            {
                var name = $"template_{Guid.NewGuid():N}";
                await ExecuteAsync($"CREATE DATABASE {name}");
                // Without a pool: PostgreSQL does not copy a database that still has connections.
                var connectionString = new NpgsqlConnectionStringBuilder(ConnectionStringTo(name)) { Pooling = false };
                var services = new ServiceCollection().AddLogging();
                ModuleCatalog.AddModuleDatabases(services, connectionString.ConnectionString);
                await using var provider = services.BuildServiceProvider();
                var migrator = ActivatorUtilities.CreateInstance<ModuleMigrator>(provider);
                await migrator.MigrateAsync(TextWriter.Null);
                await ExecuteAsync($"ALTER DATABASE {name} WITH ALLOW_CONNECTIONS false");
                TemplateContexts = migrator.Modules.Select(m => m.ContextType).ToHashSet();
                _template = name;
            }

            return _template;
        }
        finally
        {
            _templateGate.Release();
        }
    }

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(Container.GetConnectionString());
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private string ConnectionStringTo(string database) =>
        new NpgsqlConnectionStringBuilder(Container.GetConnectionString())
        {
            Database = database,
            ConnectionIdleLifetime = 10,
            ConnectionPruningInterval = 2,
        }.ConnectionString;
}

/// <summary>
/// OpenSearch, the search engine of compose.yaml (ADR-0094), single node without the security plugin, as locally.
/// Tests share it: each gives its indexes a prefix of its own.
/// </summary>
public sealed class OpenSearchFixture : ContainerFixture<IContainer>
{
    private const ushort _port = 9200;

    protected override string ImageName => "opensearchproject/opensearch";

    /// <summary>The REST API of the running container.</summary>
    public Uri Url => new($"http://{Container.Hostname}:{Container.GetMappedPublicPort(_port)}/");

    protected override IContainer Build(string image) => new ContainerBuilder(image)
        .WithPortBinding(_port, assignRandomHostPort: true)
        .WithEnvironment("discovery.type", "single-node")
        .WithEnvironment("DISABLE_SECURITY_PLUGIN", "true")
        .WithEnvironment("DISABLE_INSTALL_DEMO_CONFIG", "true")
        .WithEnvironment("OPENSEARCH_JAVA_OPTS", "-Xms512m -Xmx512m")
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r
            .ForPort(_port).ForPath("/_cluster/health")))
        .Build();
}

/// <summary>
/// Mailpit, the mail catcher of compose.yaml: the application sends to its SMTP port, a test reads the letter through
/// its API (<see cref="MailpitClient"/>). Accepts any SMTP login, so the authenticated path is tested too.
/// </summary>
public sealed class MailpitFixture : ContainerFixture<IContainer>
{
    private const ushort _smtpPort = 1025;
    private const ushort _apiPort = 8025;

    protected override string ImageName => "axllent/mailpit";

    public string SmtpHost => Container.Hostname;

    public int SmtpMappedPort => Container.GetMappedPublicPort(_smtpPort);

    /// <summary>A client of the Mailpit API; dispose it after the test.</summary>
    public MailpitClient CreateClient() =>
        new(new Uri($"http://{Container.Hostname}:{Container.GetMappedPublicPort(_apiPort)}/"));

    protected override IContainer Build(string image) => new ContainerBuilder(image)
        .WithPortBinding(_smtpPort, assignRandomHostPort: true)
        .WithPortBinding(_apiPort, assignRandomHostPort: true)
        .WithEnvironment("MP_SMTP_AUTH_ACCEPT_ANY", "true")
        .WithEnvironment("MP_SMTP_AUTH_ALLOW_INSECURE", "true")
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(_apiPort).ForPath("/readyz")))
        .Build();
}

/// <summary>
/// ClickHouse, the analytics database of compose.yaml (ADR-0234), with a user and a password. Tests share it: each works
/// in a database of its own (<see cref="CreateDatabaseAsync"/>).
/// </summary>
public sealed class ClickHouseFixture : ContainerFixture<IContainer>
{
    public const string User = "platform";
    public const string Password = "platform-test";

    private const ushort _port = 8123;

    protected override string ImageName => "clickhouse/clickhouse-server";

    /// <summary>The HTTP interface of the running container.</summary>
    public Uri Url => new($"http://{Container.Hostname}:{Container.GetMappedPublicPort(_port)}/");

    /// <summary>Creates a new empty database and returns its name.</summary>
    public async Task<string> CreateDatabaseAsync()
    {
        var name = $"test_{Guid.NewGuid():N}";
        await QueryAsync("default", $"CREATE DATABASE {name}");
        return name;
    }

    /// <summary>Runs a statement; the answer as text, columns separated by tabs and rows by line ends.</summary>
    public async Task<string> QueryAsync(string database, string sql)
    {
        using var http = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(Url, $"?database={database}"))
        {
            Content = new StringContent(sql),
        };
        request.Headers.Add("X-ClickHouse-User", User);
        request.Headers.Add("X-ClickHouse-Key", Password);
        using var response = await http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return response.IsSuccessStatusCode ? text.TrimEnd('\n') : throw new InvalidOperationException(text);
    }

    protected override IContainer Build(string image) => new ContainerBuilder(image)
        .WithPortBinding(_port, assignRandomHostPort: true)
        .WithEnvironment("CLICKHOUSE_USER", User)
        .WithEnvironment("CLICKHOUSE_PASSWORD", Password)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(_port).ForPath("/ping")))
        .Build();
}
