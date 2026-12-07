using System.Buffers;
using System.Buffers.Binary;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using Platform.Configuration;
using Platform.Modules.Notifications.Settings;

namespace Platform.Modules.Notifications.Mails;

/// <summary>What a letter belongs to and its link unsubscribes from (E12-08, ADR-0214); the value is in the tokens sent.</summary>
public enum MailList
{
    /// <summary>The letters about notifications: every event of the settings but the digest.</summary>
    Notifications = 1,

    /// <summary>The weekly digest.</summary>
    Digest = 2,
}

/// <summary>The lists in the settings (ADR-0212) and in the API.</summary>
public static class MailLists
{
    /// <summary>The rows of the settings whose mail the list is.</summary>
    public static IReadOnlyList<NotificationEvent> EventsOf(MailList list) =>
        list == MailList.Digest
            ? [NotificationEvent.Digest]
            :
            [
                .. NotificationSettingsRules.Events.Where(e =>
                    e != NotificationEvent.Digest && NotificationSettingsRules.Has(e, NotificationChannel.Mail)),
            ];

    public static string NameOf(MailList list) => list == MailList.Digest ? "digest" : "notifications";
}

/// <summary>
/// The signed tokens of the unsubscribe links (E12-08, ADR-0214): <c>base64url(payload ‖ HMAC-SHA256)</c>. A token of a letter
/// holds the list and the account and never expires: the link of an old letter works. The answer to an unsubscription
/// gives another kind, the undo token, with the moment of the unsubscription: for <see cref="UndoLifetime"/> it turns back
/// on what that unsubscription turned off and nothing else. Each kind has its own key derived from the setting, so neither
/// passes for the other or for anything else signed with the setting. The previous key only checks, for a rotation.
/// </summary>
public sealed class UnsubscribeTokens
{
    public const string KeyKey = "Notifications:Mail:UnsubscribeKey";
    public const string PreviousKeyKey = "Notifications:Mail:PreviousUnsubscribeKey";
    public const int KeyMinLength = 32;

    /// <summary>How long after an unsubscription its page can undo it without a sign-in.</summary>
    public static readonly TimeSpan UndoLifetime = TimeSpan.FromHours(1);

    private const string _linkPurpose = "platform.notifications.unsubscribe.link";
    private const string _undoPurpose = "platform.notifications.unsubscribe.undo";
    private const int _linkLength = 1 + 16;
    private const int _undoLength = _linkLength + 8;

    private readonly byte[][] _keys;

    private UnsubscribeTokens(IEnumerable<string> keys) => _keys = [.. keys.Select(Encoding.UTF8.GetBytes)];

    /// <summary>The same in the API, which checks, and in the workers, which sign.</summary>
    public static IReadOnlyList<Setting> Settings { get; } =
    [
        new(KeyKey, "key that signs the unsubscribe links of the notification mails, at least 32 characters; the same in the API and in the workers")
        {
            Secret = true,
            RequiredWhen = c => !string.IsNullOrEmpty(c[NotificationMailSettings.SiteUrlKey]),
        },
        new(PreviousKeyKey, "previous key of the unsubscribe links: after a rotation the links of the letters already sent keep working")
        {
            Secret = true,
        },
    ];

    /// <summary>The keys as configured; a short one stops the host at the start. Without any no token is valid.</summary>
    public static UnsubscribeTokens Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var keys = new List<string>();
        foreach (var name in new[] { KeyKey, PreviousKeyKey })
        {
            if (configuration[name] is not { Length: > 0 } key)
            {
                continue;
            }

            if (key.Length < KeyMinLength)
            {
                // Without the value: it is a secret.
                throw new InvalidOperationException($"{name}: expected at least {KeyMinLength} characters.");
            }

            keys.Add(key);
        }

        return new UnsubscribeTokens(keys);
    }

    /// <summary>The token of a letter of the list to the account.</summary>
    public string Sign(Guid account, MailList list)
    {
        Span<byte> payload = stackalloc byte[_linkLength];
        Write(payload, account, list);
        return Seal(_linkPurpose, payload);
    }

    /// <summary>The account and the list of a letter's token; <c>null</c> for anything this key did not sign.</summary>
    public (Guid Account, MailList List)? Read(string? token) =>
        Open(_linkPurpose, token, _linkLength) is { } payload ? Parse(payload) : null;

    /// <summary>The token that undoes the unsubscription of <paramref name="at"/>, a moment of whole microseconds.</summary>
    public string SignUndo(Guid account, MailList list, DateTimeOffset at)
    {
        Span<byte> payload = stackalloc byte[_undoLength];
        Write(payload, account, list);
        BinaryPrimitives.WriteInt64BigEndian(payload[_linkLength..], at.UtcTicks);
        return Seal(_undoPurpose, payload);
    }

    /// <summary>The unsubscription an undo token names; <c>null</c> for an expired or foreign one.</summary>
    public (Guid Account, MailList List, DateTimeOffset At)? ReadUndo(string? token, DateTimeOffset now)
    {
        if (Open(_undoPurpose, token, _undoLength) is not { } payload || Parse(payload) is not { } link)
        {
            return null;
        }

        var at = new DateTimeOffset(BinaryPrimitives.ReadInt64BigEndian(payload.AsSpan(_linkLength)), TimeSpan.Zero);
        return now - at <= UndoLifetime ? (link.Account, link.List, at) : null;
    }

    private static void Write(Span<byte> payload, Guid account, MailList list)
    {
        payload[0] = (byte)list;
        account.TryWriteBytes(payload[1..], bigEndian: true, out _);
    }

    private static (Guid Account, MailList List)? Parse(byte[] payload) =>
        Enum.IsDefined((MailList)payload[0])
            ? (new Guid(payload.AsSpan(1, 16), bigEndian: true), (MailList)payload[0])
            : null;

    private static byte[] Mac(byte[] key, string purpose, ReadOnlySpan<byte> payload) =>
        HMACSHA256.HashData(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(purpose)), payload);

    private string Seal(string purpose, ReadOnlySpan<byte> payload) =>
        _keys.Length == 0
            ? throw new InvalidOperationException($"{KeyKey} is not set: no letter can be signed.")
            : Base64Url.EncodeToString([.. payload, .. Mac(_keys[0], purpose, payload)]);

    private byte[]? Open(string purpose, string? token, int length)
    {
        var size = length + HMACSHA256.HashSizeInBytes;
        Span<byte> bytes = stackalloc byte[size];
        if (token is null || token.Length != Base64Url.GetEncodedLength(size)
            // This overload answers a foreign character with a status; the Try one throws.
            || Base64Url.DecodeFromChars(token, bytes, out _, out var written) != OperationStatus.Done || written != size)
        {
            return null;
        }

        var payload = bytes[..length];
        var signed = false;
        foreach (var key in _keys)
        {
            signed |= CryptographicOperations.FixedTimeEquals(bytes[length..], Mac(key, purpose, payload));
        }

        return signed ? payload.ToArray() : null;
    }
}
