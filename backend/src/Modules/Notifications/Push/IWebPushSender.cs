namespace Platform.Modules.Notifications.Push;

/// <summary>Where a push goes: a browser's subscription (E12-06).</summary>
/// <param name="Endpoint">The push service's address of the browser.</param>
/// <param name="P256dh">The browser's public key, base64url.</param>
/// <param name="Auth">The browser's authentication secret, base64url.</param>
public sealed record WebPushTarget(string Endpoint, string P256dh, string Auth);

/// <summary>What became of one push.</summary>
public enum WebPushOutcome
{
    /// <summary>The push service took the message.</summary>
    Delivered,

    /// <summary>The push service no longer knows the subscription (404 or 410): it is deleted.</summary>
    Gone,

    /// <summary>Anything else (the service is down, refused the message); the subscription stays, nothing is retried.</summary>
    Failed,
}

/// <summary>
/// The browsers' push services behind an interface (E12-06, ADR-0200): <see cref="VapidWebPushSender"/> signs with the
/// owner's VAPID keys, <see cref="FakeWebPushSender"/> stands in for it in tests. It never throws for a failed
/// delivery: push is best effort, and a retry of the consumer would send the others twice.
/// </summary>
public interface IWebPushSender
{
    /// <summary>Sends <paramref name="payload"/> (JSON) to one browser, encrypted for it.</summary>
    Task<WebPushOutcome> SendAsync(WebPushTarget target, string payload, CancellationToken ct);
}
