using Microsoft.Extensions.Configuration;
using Platform.Configuration;
using Platform.Messaging;

namespace Platform.Telegram.Bridge;

/// <summary>
/// The broker between the core and the Telegram gateway (ADR-0236), read by both sides; each is described in docs/CONFIG.md.
/// </summary>
public static class TelegramBridgeSettings
{
    /// <summary>Name of the connection string: the core's own broker, or a virtual host only the bridge uses.</summary>
    public const string ConnectionName = "TelegramRabbitMq";

    public const string ConnectionKey = "ConnectionStrings:" + ConnectionName;
    public const string CaFileKey = "Telegram:RabbitMq:CaFile";
    public const string CertificateFileKey = "Telegram:RabbitMq:CertificateFile";
    public const string KeyFileKey = "Telegram:RabbitMq:KeyFile";

    /// <summary>What the core reads: without the connection string the bridge is off.</summary>
    public static IReadOnlyList<Setting> Core { get; } = Settings(required: false);

    /// <summary>What the gateway reads: it has nothing to do without the broker.</summary>
    public static IReadOnlyList<Setting> Gateway { get; } = Settings(required: true);

    /// <summary>The broker, or <c>null</c> when the bridge is off.</summary>
    public static RabbitMqEndpoint? ReadEndpoint(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var value = configuration[ConnectionKey];
        return string.IsNullOrWhiteSpace(value) ? null : RabbitMqEndpoint.Parse(value, ConnectionName);
    }

    /// <summary>The certificates of an <c>amqps://</c> connection.</summary>
    public static RabbitMqTls ReadTls(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var certificate = Path(configuration, CertificateFileKey);
        var key = Path(configuration, KeyFileKey);
        return certificate is null == key is null
            ? new RabbitMqTls(Path(configuration, CaFileKey), certificate, key)
            : throw new InvalidOperationException($"{CertificateFileKey} and {KeyFileKey} go together: give both or neither.");
    }

    private static string? Path(IConfiguration configuration, string key) =>
        configuration[key] is { } path && !string.IsNullOrWhiteSpace(path) ? path : null;

    private static IReadOnlyList<Setting> Settings(bool required) =>
    [
        new(ConnectionKey, "broker between the core and the Telegram gateway: amqp:// or amqps://user:password@host:port/vhost")
        {
            Secret = true,
            RequiredWhen = required ? Setting.Always : null,
        },
        new(CaFileKey, "PEM file of the authority that signed the broker's certificate, for amqps://; the system's ones without it"),
        new(CertificateFileKey, "PEM file of the client certificate, for a broker that asks for one"),
        new(KeyFileKey, "PEM file of the client certificate's private key"),
    ];
}
