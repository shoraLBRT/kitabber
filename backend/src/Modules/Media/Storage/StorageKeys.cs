using System.Security.Cryptography;

namespace Platform.Modules.Media.Storage;

/// <summary>
/// Keys of objects in the storage (ADR-0030). An original's key is 128 random bits from a cryptographic generator:
/// it says nothing of the owner, the file's name, the time or the media's identifier, so it cannot be guessed from
/// any of them or from another key.
/// </summary>
public static class StorageKeys
{
    /// <summary>The prefix of originals; derived files (sizes, posters, transcodes) will get prefixes of their own.</summary>
    public const string OriginalsPrefix = "originals/";

    /// <summary>The number of random bytes in a key.</summary>
    public const int RandomBytes = 16;

    /// <summary>A new key for an original: <c>originals/</c> and 32 lower-case hex digits.</summary>
    public static string NewOriginal() =>
        OriginalsPrefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(RandomBytes));

    /// <summary>The prefix of transcoded videos (ADR-0135): a folder of HLS playlists, segments and the poster.</summary>
    public const string VideosPrefix = "videos/";

    /// <summary>A new folder for a transcoded video: <c>videos/</c> and 32 lower-case hex digits, unrelated to its original.</summary>
    public static string NewVideo() =>
        VideosPrefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(RandomBytes));

    /// <summary>The prefix of the looping videos of animated GIFs (ADR-0164): a folder of an MP4 and a WebM.</summary>
    public const string LoopsPrefix = "loops/";

    /// <summary>A new folder for the videos of a GIF: <c>loops/</c> and 32 lower-case hex digits, unrelated to its original.</summary>
    public static string NewLoop() =>
        LoopsPrefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(RandomBytes));

    /// <summary>
    /// The inbox of the Telegram gateway (ADR-0003, ADR-0240): a downloaded file waits here until the core takes it into
    /// the library through the upload's checks; it is then removed.
    /// </summary>
    public const string TelegramInboxPrefix = "telegram-inbox/";

    /// <summary>A new key in the Telegram inbox: <c>telegram-inbox/</c> and 32 lower-case hex digits.</summary>
    public static string NewTelegramInbox() =>
        TelegramInboxPrefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(RandomBytes));
}
