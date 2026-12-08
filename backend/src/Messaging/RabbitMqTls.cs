using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using MassTransit;

namespace Platform.Messaging;

/// <summary>
/// The certificates of an <c>amqps://</c> connection (ADR-0236), PEM files. Without them the broker's certificate must be
/// trusted by the system and the client shows none.
/// </summary>
/// <param name="CaFile">The authority that signed the broker's certificate; given, no other is trusted.</param>
/// <param name="CertificateFile">The client's certificate, for a broker that asks for one.</param>
/// <param name="KeyFile">The private key of the client's certificate.</param>
public sealed record RabbitMqTls(string? CaFile = null, string? CertificateFile = null, string? KeyFile = null);

public static class RabbitMqHostExtensions
{
    /// <summary>Points the bus at <paramref name="endpoint"/>, over TLS when its address says so.</summary>
    public static void Host(this IRabbitMqBusFactoryConfigurator bus, RabbitMqEndpoint endpoint, RabbitMqTls? tls = null)
    {
        ArgumentNullException.ThrowIfNull(bus);
        ArgumentNullException.ThrowIfNull(endpoint);
        bus.Host(endpoint.Host, endpoint.Port, endpoint.VirtualHost, host =>
        {
            host.Username(endpoint.Username);
            host.Password(endpoint.Password);
            if (endpoint.Tls)
            {
                host.UseSsl(ssl => Configure(ssl, endpoint, tls ?? new RabbitMqTls()));
            }
        });
    }

    private static void Configure(IRabbitMqSslConfigurator ssl, RabbitMqEndpoint endpoint, RabbitMqTls tls)
    {
        ssl.ServerName = endpoint.Host;
        ssl.Protocol = SslProtocols.Tls12 | SslProtocols.Tls13;
        var authority = tls.CaFile is null ? null : X509CertificateLoader.LoadCertificateFromFile(tls.CaFile);
        // With an authority of our own the system's verdict does not matter: only that authority counts.
        ssl.CertificateValidationCallback = (_, certificate, chain, errors) => authority is null
            ? errors == SslPolicyErrors.None
            : SignedBy(authority, certificate, chain, errors);

        if (tls.CertificateFile is not null)
        {
            using var pem = X509Certificate2.CreateFromPemFile(tls.CertificateFile, tls.KeyFile);
            // Windows cannot use the key of a PEM file in TLS until it has been through PKCS#12.
            ssl.Certificate = X509CertificateLoader.LoadPkcs12(pem.Export(X509ContentType.Pkcs12), password: null);
        }
    }

    private static bool SignedBy(
        X509Certificate2 authority, X509Certificate? certificate, X509Chain? presented, SslPolicyErrors errors)
    {
        // Another host name or no certificate at all is never forgiven.
        if (certificate is null || (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) != SslPolicyErrors.None)
        {
            return false;
        }

        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(authority);
        // A private authority publishes no revocation lists.
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.ApplicationPolicy.Add(new("1.3.6.1.5.5.7.3.1"));
        foreach (var element in presented?.ChainElements ?? Enumerable.Empty<X509ChainElement>())
        {
            chain.ChainPolicy.ExtraStore.Add(element.Certificate);
        }

        using var server = new X509Certificate2(certificate);
        return chain.Build(server);
    }
}
