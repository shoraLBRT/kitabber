using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Configurations;
using Platform.Testing.Containers;
using Testcontainers.RabbitMq;

[assembly: AssemblyFixture(typeof(Platform.Telegram.IntegrationTests.BridgeBroker))]
[assembly: AssemblyFixture(typeof(Platform.Telegram.IntegrationTests.TlsBroker))]

namespace Platform.Telegram.IntegrationTests;

/// <summary>
/// A broker only these tests use, as a stand would set it up: the core works in <c>/</c>, every test gets a virtual host
/// for its bridge, and the gateway's user has rights to the two queues there and to nothing else.
/// </summary>
public sealed class BridgeBroker : ContainerFixture<RabbitMqContainer>
{
    private const string _gatewayUser = "telegram-gateway";
    private int _hosts;

    /// <summary>The core's bus: the owner of the broker.</summary>
    public string Core => Container.GetConnectionString();

    protected override string ImageName => "rabbitmq";

    /// <summary>A new virtual host: how the core and how the gateway connects to it.</summary>
    public async Task<(string Core, string Gateway)> CreateBridgeAsync()
    {
        var core = new Uri(Core);
        var vhost = $"telegram-{Interlocked.Increment(ref _hosts)}";
        var coreUser = core.UserInfo.Split(':')[0];
        await RabbitAsync("add_vhost", vhost);
        await RabbitAsync("set_permissions", "-p", vhost, coreUser, ".*", ".*", ".*");
        if (_hosts == 1)
        {
            await RabbitAsync("add_user", _gatewayUser, "fixture");
        }

        // The same rights as docs/DEPLOY.md gives the gateway.
        const string queues = "^telegram-(events|commands)(_error|_skipped)?$";
        await RabbitAsync("set_permissions", "-p", vhost, _gatewayUser, queues, queues, queues);
        return ($"amqp://{core.UserInfo}@{core.Host}:{core.Port}/{vhost}", $"amqp://{_gatewayUser}:fixture@{core.Host}:{core.Port}/{vhost}");
    }

    public Task StopAsync() => RabbitAsync("stop_app");

    public Task StartAsync() => RabbitAsync("start_app");

    /// <summary>The messages in the queues of a virtual host.</summary>
    public async Task<Dictionary<string, int>> QueuesAsync(string connection)
    {
        var output = await RabbitAsync("-q", "list_queues", "-p", new Uri(connection).AbsolutePath.Trim('/'), "name", "messages", "--no-table-headers");
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split('\t'))
            .Where(parts => parts.Length == 2)
            .ToDictionary(parts => parts[0], parts => int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture));
    }

    protected override RabbitMqContainer Build(string image) => new RabbitMqBuilder(image).Build();

    private async Task<string> RabbitAsync(params string[] args)
    {
        var result = await Container.ExecAsync(["rabbitmqctl", .. args], TestContext.Current.CancellationToken);
        return result.ExitCode == 0
            ? result.Stdout
            : throw new InvalidOperationException($"rabbitmqctl {args[0]}: {result.Stderr}{result.Stdout}");
    }
}

/// <summary>A broker that speaks only TLS and asks the client for a certificate of the same private authority.</summary>
public sealed class TlsBroker : ContainerFixture<RabbitMqContainer>
{
    private const int _port = 5671;

    public string ConnectionString
    {
        get
        {
            var plain = new UriBuilder(Container.GetConnectionString()) { Scheme = "amqps", Host = "localhost" };
            plain.Port = Container.GetMappedPublicPort(_port);
            return plain.Uri.AbsoluteUri;
        }
    }

    public TestAuthority Authority { get; } = new("Bridge fixture");

    protected override string ImageName => "rabbitmq";

    protected override RabbitMqContainer Build(string image)
    {
        var server = Authority.Issue("localhost");
        const UnixFileModes readable = UnixFileModes.UserRead | UnixFileModes.GroupRead | UnixFileModes.OtherRead;
        return new RabbitMqBuilder(image)
            .WithPortBinding(_port, assignRandomHostPort: true)
            .WithResourceMapping(File.ReadAllBytes(Authority.CaFile), FilePath.Of("/tls/ca.pem"), fileMode: readable)
            .WithResourceMapping(File.ReadAllBytes(server.CertificateFile), FilePath.Of("/tls/server.pem"), fileMode: readable)
            .WithResourceMapping(File.ReadAllBytes(server.KeyFile), FilePath.Of("/tls/server.key"), fileMode: readable)
            .WithResourceMapping(
                """
                listeners.ssl.default = 5671
                ssl_options.cacertfile = /tls/ca.pem
                ssl_options.certfile = /tls/server.pem
                ssl_options.keyfile = /tls/server.key
                ssl_options.verify = verify_peer
                ssl_options.fail_if_no_peer_cert = true

                """u8.ToArray(),
                FilePath.Of("/etc/rabbitmq/conf.d/30-tls.conf"),
                fileMode: readable)
            .Build();
    }
}

/// <summary>A certificate authority that lives in the output folder of the tests.</summary>
public sealed class TestAuthority
{
    private readonly string _folder =
        Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "tls", Guid.NewGuid().ToString("N"))).FullName;
    private readonly X509Certificate2 _authority;

    public TestAuthority(string name)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        _authority = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        CaFile = Write("ca.pem", _authority.ExportCertificatePem());
    }

    public string CaFile { get; }

    public (string CertificateFile, string KeyFile) Issue(string name)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(name);
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new("1.3.6.1.5.5.7.3.1"), new("1.3.6.1.5.5.7.3.2")], false));
        using var certificate = request.Create(
            _authority, _authority.NotBefore, _authority.NotAfter, RandomNumberGenerator.GetBytes(8));
        return (Write($"{name}.pem", certificate.ExportCertificatePem()), Write($"{name}.key", key.ExportPkcs8PrivateKeyPem()));
    }

    private string Write(string name, string text)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllText(path, text);
        return path;
    }
}
