namespace Platform.Modules.Notifications.Push;

/// <summary>
/// A browser that agreed to take push for an account (E12-06, ADR-0200): the push service's address of the browser and
/// the keys the message is encrypted with (RFC 8291). One row per address: the same browser signed in as another
/// account moves to it. A push service that answers 404 or 410 has dropped it, and the row goes.
/// </summary>
public sealed class WebPushSubscription
{
    public const int EndpointMaxLength = 2048;

    public const int KeyMaxLength = 256;

    public Guid Id { get; set; }

    public Guid AccountId { get; set; }

    /// <summary>The push service's address of the browser (an <c>https:</c> URL); unique.</summary>
    public string Endpoint { get; set; } = string.Empty;

    /// <summary>The browser's public key, base64url.</summary>
    public string P256dh { get; set; } = string.Empty;

    /// <summary>The browser's authentication secret, base64url.</summary>
    public string Auth { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }
}
