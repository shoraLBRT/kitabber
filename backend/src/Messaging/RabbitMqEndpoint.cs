namespace Platform.Messaging;

/// <summary>
/// The broker address taken apart from an <c>amqp://user:password@host:port/vhost</c> connection string;
/// <c>amqps://</c> means TLS.
/// </summary>
public sealed record RabbitMqEndpoint(
    string Host, ushort Port, string VirtualHost, string Username, string Password, bool Tls = false)
{
    public const ushort DefaultPort = 5672;
    public const ushort DefaultTlsPort = 5671;

    public static RabbitMqEndpoint Parse(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                $"ConnectionStrings:{MessagingServiceCollectionExtensions.RabbitMqConnectionName} is not set: " +
                $"give amqp://user:password@host:port/ or set {MessagingServiceCollectionExtensions.TransportKey} = InMemory.");
        }

        return Parse(connectionString, MessagingServiceCollectionExtensions.RabbitMqConnectionName);
    }

    /// <summary>Reads the connection string called <paramref name="name"/>; the errors name it and never show its value.</summary>
    public static RabbitMqEndpoint Parse(string connectionString, string name)
    {
        if (!Uri.TryCreate(connectionString, UriKind.Absolute, out var uri) || uri.Scheme is not ("amqp" or "amqps"))
        {
            throw new InvalidOperationException($"ConnectionStrings:{name} must be an amqp:// or amqps:// URI.");
        }

        var tls = uri.Scheme == "amqps";
        var user = uri.UserInfo.Split(':', 2);
        var vhost = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/'));
        return new RabbitMqEndpoint(
            uri.Host,
            uri.IsDefaultPort || uri.Port < 0 ? (tls ? DefaultTlsPort : DefaultPort) : (ushort)uri.Port,
            vhost.Length == 0 ? "/" : vhost,
            user[0].Length == 0 ? "guest" : Uri.UnescapeDataString(user[0]),
            user.Length < 2 ? "guest" : Uri.UnescapeDataString(user[1]),
            tls);
    }

    public override string ToString() => $"{(Tls ? "amqps" : "amqp")}://{Username}@{Host}:{Port}/{VirtualHost}";
}
