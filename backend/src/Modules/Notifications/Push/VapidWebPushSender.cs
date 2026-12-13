using System.Net;
using Lib.Net.Http.WebPush;
using Lib.Net.Http.WebPush.Authentication;
using Microsoft.Extensions.Logging;
using Platform.Http.Outbound;

namespace Platform.Modules.Notifications.Push;

/// <summary>
/// Browser push through the browsers' own push services (RFC 8030), the message encrypted for the browser (RFC 8291)
/// and signed with the owner's VAPID keys (RFC 8292), by Lib.Net.Http.WebPush (MIT, ADR-0200). A message lives a day
/// in the push service while the device is offline.
/// </summary>
public sealed partial class VapidWebPushSender : IWebPushSender, IDisposable
{
    /// <summary>How long the push service keeps a message for a device that is offline.</summary>
    public static readonly TimeSpan TimeToLive = TimeSpan.FromDays(1);

    private readonly PushServiceClient _client;
    private readonly VapidAuthentication _vapid;
    private readonly ILogger<VapidWebPushSender> _logger;

    public VapidWebPushSender(HttpClient http, WebPushSettings settings, ILogger<VapidWebPushSender> logger)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _vapid = new VapidAuthentication(settings.PublicKey, settings.PrivateKey) { Subject = settings.Subject };
        _client = new PushServiceClient(http) { DefaultAuthentication = _vapid, AutoRetryAfter = false };
        _logger = logger;
    }

    /// <summary>
    /// The handler of the sender's client (E17-06, ADR-0263): the push service's address comes from the browser, that
    /// is from a user, so the client connects to public addresses only and follows no redirect.
    /// </summary>
    public static SocketsHttpHandler CreateHandler(IDnsResolver resolver) => new SafeConnector(resolver).CreateHandler();

    public async Task<WebPushOutcome> SendAsync(WebPushTarget target, string payload, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(target);
        var subscription = new PushSubscription { Endpoint = target.Endpoint };
        subscription.SetKey(PushEncryptionKeyName.P256DH, target.P256dh);
        subscription.SetKey(PushEncryptionKeyName.Auth, target.Auth);
        var message = new PushMessage(payload)
        {
            TimeToLive = (int)TimeToLive.TotalSeconds,
            Urgency = PushMessageUrgency.Normal,
        };
        try
        {
            await _client.RequestPushMessageDeliveryAsync(subscription, message, ct);
            return WebPushOutcome.Delivered;
        }
        catch (PushServiceClientException e) when (e.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
        {
            return WebPushOutcome.Gone;
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            NotDelivered(_logger, e, new Uri(target.Endpoint).Host);
            return WebPushOutcome.Failed;
        }
    }

    public void Dispose() => _vapid.Dispose();

    [LoggerMessage(Level = LogLevel.Warning, Message = "A push was not delivered by the push service {Host}")]
    private static partial void NotDelivered(ILogger logger, Exception exception, string host);
}
