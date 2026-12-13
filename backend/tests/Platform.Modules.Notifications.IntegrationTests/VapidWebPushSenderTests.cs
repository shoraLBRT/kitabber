using System.Net;
using System.Security.Cryptography;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Http.Outbound;
using Platform.Modules.Notifications.Push;

namespace Platform.Modules.Notifications.IntegrationTests;

/// <summary>
/// E12-06 (ADR-0200): the real sender against a push service faked at the HTTP level — the message is posted to the
/// browser's endpoint encrypted (aes128gcm) and signed with the VAPID key; 404 and 410 mean the subscription is gone,
/// anything else failed; nothing throws. And the settings: push is off unless configured.
/// </summary>
public sealed class VapidWebPushSenderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(HttpStatusCode.Created, WebPushOutcome.Delivered)]
    [InlineData(HttpStatusCode.Gone, WebPushOutcome.Gone)]
    [InlineData(HttpStatusCode.NotFound, WebPushOutcome.Gone)]
    [InlineData(HttpStatusCode.TooManyRequests, WebPushOutcome.Failed)]
    [InlineData(HttpStatusCode.InternalServerError, WebPushOutcome.Failed)]
    public async Task TheAnswerOfThePushServiceDecidesTheOutcome(HttpStatusCode status, WebPushOutcome expected)
    {
        var service = new PushService(status);
        using var sender = Sender(service);

        var outcome = await sender.SendAsync(Browser(), """{"id":"1"}""", Ct);

        Assert.Equal(expected, outcome);
        var request = Assert.Single(service.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://push.example.test/send/1", request.Uri);
        Assert.Equal("aes128gcm", request.Encoding);
        Assert.StartsWith("vapid t=", request.Authorization, StringComparison.Ordinal);
        Assert.Contains(", k=", request.Authorization, StringComparison.Ordinal);
        Assert.Equal(((int)VapidWebPushSender.TimeToLive.TotalSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture), request.Ttl);
        Assert.True(request.Length > 16, "the body is not the encrypted message");
    }

    [Fact]
    public async Task AServiceThatCannotBeReachedIsAFailure()
    {
        using var sender = Sender(new PushService(HttpStatusCode.OK) { Unreachable = true });

        Assert.Equal(WebPushOutcome.Failed, await sender.SendAsync(Browser(), "{}", Ct));
    }

    [Fact]
    public async Task APushServiceWhoseNameResolvesInsideIsNeverConnected()
    {
        // E17-06 (ADR-0263): the real handler; the name passed the subscription's rules but resolves to a service
        // listening inside — here on loopback — and the sender must not even open a connection to it.
        using var inside = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        inside.Start();
        var port = ((IPEndPoint)inside.LocalEndpoint).Port;
        var resolver = new Resolver(IPAddress.Loopback);
        using var sender = Sender(VapidWebPushSender.CreateHandler(resolver));

        var outcome = await sender.SendAsync(Browser($"https://push.example.test:{port}/send/1"), "{}", Ct);

        Assert.Equal(WebPushOutcome.Failed, outcome);
        Assert.Equal(["push.example.test"], resolver.Asked);
        Assert.False(inside.Pending(), "The sender connected to an address inside the network.");
    }

    [Fact]
    public void PushIsOffUnlessConfigured()
    {
        Assert.Equal(WebPushProvider.Off, WebPushSettings.Read(Config()).Provider);
        Assert.False(WebPushSettings.Read(Config()).Enabled);
        var fake = WebPushSettings.Read(Config((WebPushSettings.ProviderKey, "fake")));
        Assert.Equal((WebPushProvider.Fake, WebPushSettings.FakePublicKey), (fake.Provider, fake.PublicKey));
        var vapid = WebPushSettings.Read(Config(
            (WebPushSettings.ProviderKey, "Vapid"), (WebPushSettings.PublicKeyKey, "pub"),
            (WebPushSettings.PrivateKeyKey, "priv"), (WebPushSettings.SubjectKey, "mailto:a@example.test")));
        Assert.Equal(("pub", "priv", "mailto:a@example.test"), (vapid.PublicKey, vapid.PrivateKey, vapid.Subject));
    }

    private static VapidWebPushSender Sender(HttpMessageHandler service)
    {
        using var server = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var key = server.ExportParameters(true);
        var settings = new WebPushSettings(
            WebPushProvider.Vapid, PublicKeyOf(key), Base64Url(key.D!), "mailto:push@example.test");
        return new VapidWebPushSender(new HttpClient(service), settings, NullLogger<VapidWebPushSender>.Instance);
    }

    // A browser's subscription: its own P-256 key and a 16-byte secret.
    private static WebPushTarget Browser(string endpoint = "https://push.example.test/send/1")
    {
        using var browser = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        return new WebPushTarget(
            endpoint,
            PublicKeyOf(browser.ExportParameters(false)),
            Base64Url(RandomNumberGenerator.GetBytes(16)));
    }

    private static string PublicKeyOf(ECParameters key) => Base64Url([0x04, .. key.Q.X!, .. key.Q.Y!]);

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value)))
            .Build();

    private sealed class Resolver(IPAddress address) : IDnsResolver
    {
        public List<string> Asked { get; } = [];

        public Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct)
        {
            Asked.Add(host);
            return Task.FromResult<IPAddress[]>([address]);
        }
    }

    private sealed record Seen(HttpMethod Method, string Uri, string? Encoding, string? Authorization, string? Ttl, long Length);

    private sealed class PushService(HttpStatusCode status) : HttpMessageHandler
    {
        public List<Seen> Requests { get; } = [];

        public bool Unreachable { get; init; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (Unreachable)
            {
                throw new HttpRequestException("No route to the push service.");
            }

            var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(ct);
            Requests.Add(new Seen(
                request.Method,
                request.RequestUri!.ToString(),
                request.Content?.Headers.ContentEncoding.SingleOrDefault(),
                request.Headers.Authorization?.ToString(),
                request.Headers.TryGetValues("TTL", out var ttl) ? ttl.Single() : null,
                body.Length));
            return new HttpResponseMessage(status);
        }
    }
}
