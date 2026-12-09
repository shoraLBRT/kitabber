using System.Globalization;
using Microsoft.Extensions.Configuration;
using Platform.Configuration;
using Platform.Modules.Media.Cleanup;
using Platform.Modules.Media.ImageChecks;
using Platform.Modules.Media.Images;
using Platform.Modules.Media.LinkPreviews;
using Platform.Modules.Media.Loops;
using Platform.Modules.Media.Scanning;
using Platform.Modules.Media.Storage;
using Platform.Modules.Media.Uploads;
using Platform.Modules.Media.UrlImports;
using Platform.Modules.Media.Videos;

namespace Platform.Modules.Media;

/// <summary>The transcoder of videos (ADR-0135): FFmpeg in the workers container, or the fake for tests.</summary>
public enum VideoTranscoderProvider
{
    Ffmpeg,
    Fake,
}

/// <summary>The antivirus of uploads (E06-12, ADR-0182): ClamAV's daemon, or the fake for tests and a machine without it.</summary>
public enum MalwareScannerProvider
{
    ClamAv,
    Fake,
}

/// <summary>The limits of transcoding (E06-06, ADR-0135).</summary>
/// <param name="MaxDuration">The longest video; a longer one fails as <c>video_too_long</c>.</param>
public sealed record VideoSettings(TimeSpan MaxDuration)
{
    /// <summary>Ten minutes.</summary>
    public const int DefaultMaxDurationSeconds = 600;
}

/// <summary>The object storage of media: an S3-compatible service, or the in-memory fake for tests.</summary>
public enum StorageProvider
{
    S3,
    InMemory,
}

/// <summary>The settings of the Media module (ADR-0030); each one is described in docs/CONFIG.md.</summary>
public static class MediaSettings
{
    public const string ConnectionStringName = "Platform";
    public const string DatabaseKey = "ConnectionStrings:" + ConnectionStringName;
    public const string ProviderKey = "Media:Storage:Provider";
    public const string ServiceUrlKey = "Media:Storage:ServiceUrl";
    public const string RegionKey = "Media:Storage:Region";
    public const string BucketKey = "Media:Storage:Bucket";
    public const string AccessKeyKey = "Media:Storage:AccessKey";
    public const string SecretKeyKey = "Media:Storage:SecretKey";
    public const string CreateBucketKey = "Media:Storage:CreateBucket";
    public const string ImageMaxBytesKey = "Media:MaxBytes:Image";
    public const string VideoMaxBytesKey = "Media:MaxBytes:Video";
    public const string AudioMaxBytesKey = "Media:MaxBytes:Audio";
    public const string FileMaxBytesKey = "Media:MaxBytes:File";
    public const string ImagesBaseUrlKey = "Media:Images:BaseUrl";
    public const string ImagesKeyKey = "Media:Images:Key";
    public const string ImagesSaltKey = "Media:Images:Salt";
    public const string DefaultRegion = "us-east-1";

    /// <summary>The limits of uploads, by kind: the API's and those of the Telegram copies in the workers (ADR-0240).</summary>
    public static IReadOnlyList<Setting> Limits { get; } =
    [
        new(ImageMaxBytesKey, "largest image upload in bytes") { Default = Bytes(MediaLimits.Default.Image) },
        new(VideoMaxBytesKey, "largest video upload in bytes") { Default = Bytes(MediaLimits.Default.Video) },
        new(AudioMaxBytesKey, "largest audio upload in bytes") { Default = Bytes(MediaLimits.Default.Audio) },
        new(FileMaxBytesKey, "largest upload of another file (PDF) in bytes") { Default = Bytes(MediaLimits.Default.File) },
    ];

    /// <summary>
    /// The settings the API host checks for this module. The platform database (<see cref="DatabaseKey"/>) is not
    /// repeated here: the host already requires it.
    /// </summary>
    public static IReadOnlyList<Setting> All { get; } =
    [
        .. Storage,
        .. Limits,
        new(ImagesBaseUrlKey, "public address of imgproxy or of the CDN in front of it, for example http://localhost:8081")
        {
            RequiredWhen = Setting.Always,
        },
        new(ImagesKeyKey, "imgproxy signing key in hex: the value of IMGPROXY_KEY") { Secret = true, RequiredWhen = Setting.Always },
        new(ImagesSaltKey, "imgproxy signing salt in hex: the value of IMGPROXY_SALT") { Secret = true, RequiredWhen = Setting.Always },
        .. LinkPreviewSettings.All,
        .. UrlImportSettings.All,
        .. Gifs.GifSettings.All,
    ];

    /// <summary>
    /// The settings the workers host checks for this module (E06-06, ADR-0135): the storage and the limits, as in the API
    /// host, and the transcoding of videos.
    /// </summary>
    public static IReadOnlyList<Setting> Worker { get; } =
    [
        .. Storage,
        .. Limits,
        new(VideoTranscoderKey, "transcoder of videos: Ffmpeg, or Fake for tests and a machine without FFmpeg")
        {
            Default = nameof(VideoTranscoderProvider.Ffmpeg),
            AllowedValues = Enum.GetNames<VideoTranscoderProvider>(),
        },
        new(FfmpegPathKey, "the ffmpeg program") { Default = "ffmpeg" },
        new(FfprobePathKey, "the ffprobe program") { Default = "ffprobe" },
        new(VideoMaxDurationKey, "longest video in seconds; a longer one fails as video_too_long")
        {
            Default = VideoSettings.DefaultMaxDurationSeconds.ToString(CultureInfo.InvariantCulture),
        },
        new(GifVideoMaxFramesKey, "most frames of a GIF converted into a looping video; one with more stays an image")
        {
            Default = GifVideoSettings.DefaultMaxFrames.ToString(CultureInfo.InvariantCulture),
        },
        new(GifVideoMaxDurationKey, "longest pass of a GIF in seconds converted into a looping video; a longer one stays an image")
        {
            Default = GifVideoSettings.DefaultMaxDurationSeconds.ToString(CultureInfo.InvariantCulture),
        },
        new(AntivirusProviderKey, "antivirus of uploads: ClamAv (clamd over TCP), or Fake for tests and a machine without ClamAV")
        {
            Default = nameof(MalwareScannerProvider.ClamAv),
            AllowedValues = Enum.GetNames<MalwareScannerProvider>(),
        },
        new(AntivirusHostKey, "host of clamd, for example clamav in compose") { Default = "localhost" },
        new(AntivirusPortKey, "TCP port of clamd")
        {
            Default = ClamAvOptions.DefaultPort.ToString(CultureInfo.InvariantCulture),
        },
        new(AntivirusTimeoutKey, "longest check of one file by clamd in seconds")
        {
            Default = ClamAvOptions.DefaultTimeoutSeconds.ToString(CultureInfo.InvariantCulture),
        },
        new(ImageCheckProviderKey, "classifier of images for explicit content: Off (no check, every image is shown), or Fake for tests and a developer's machine")
        {
            Default = nameof(ImageClassifierProvider.Off),
            AllowedValues = Enum.GetNames<ImageClassifierProvider>(),
        },
        new(ImageCheckThresholdKey, "score from 0 to 1 from which an image is hidden until a moderator decides, for example 0.8")
        {
            Default = ImageCheckSettings.DefaultThreshold.ToString(CultureInfo.InvariantCulture),
        },
        new(MediaCleanupSettings.IntervalHoursKey, $"hours between cleanups of unused files, 0 to {MediaCleanupSettings.MaxIntervalHours}; 0 turns them off on this instance")
        {
            Default = MediaCleanupSettings.DefaultIntervalHours.ToString(CultureInfo.InvariantCulture),
        },
        new(MediaCleanupSettings.RetentionDaysKey, $"days an unused file is kept before the cleanup removes it, 1 to {MediaCleanupSettings.MaxRetentionDays}")
        {
            Default = MediaCleanupSettings.DefaultRetentionDays.ToString(CultureInfo.InvariantCulture),
        },
        new(MediaCleanupSettings.DryRunKey, "true: the cleanup of unused files only logs what it would remove")
        {
            Default = "false",
            AllowedValues = ["true", "false"],
        },
    ];

    public const string ImageCheckProviderKey = "Media:ImageCheck:Provider";
    public const string ImageCheckThresholdKey = "Media:ImageCheck:Threshold";

    /// <summary>
    /// The check of images (ADR-0187); a threshold that is not a number above 0 and at most 1 stops the host.
    /// </summary>
    public static ImageCheckSettings ReadImageCheck(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var provider = Enum.TryParse<ImageClassifierProvider>(configuration[ImageCheckProviderKey], ignoreCase: true, out var p)
            ? p
            : ImageClassifierProvider.Off;
        var value = configuration[ImageCheckThresholdKey];
        if (string.IsNullOrWhiteSpace(value))
        {
            return new ImageCheckSettings(provider, ImageCheckSettings.DefaultThreshold);
        }

        return double.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var threshold)
            && threshold > 0 && threshold <= 1
            ? new ImageCheckSettings(provider, threshold)
            : throw new InvalidOperationException($"{ImageCheckThresholdKey}: '{value}' is not a number above 0 and at most 1.");
    }

    public const string AntivirusProviderKey = "Media:Antivirus:Provider";
    public const string AntivirusHostKey = "Media:Antivirus:Host";
    public const string AntivirusPortKey = "Media:Antivirus:Port";
    public const string AntivirusTimeoutKey = "Media:Antivirus:TimeoutSeconds";

    public static MalwareScannerProvider ReadAntivirus(IConfiguration configuration) =>
        Enum.TryParse<MalwareScannerProvider>(configuration[AntivirusProviderKey], ignoreCase: true, out var provider)
            ? provider
            : MalwareScannerProvider.ClamAv;

    /// <summary>Where clamd listens (ADR-0182); a port or a timeout that is not a positive whole number stops the host.</summary>
    public static ClamAvOptions ReadClamAv(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return new ClamAvOptions(
            configuration[AntivirusHostKey] is { Length: > 0 } host ? host : "localhost",
            ReadPositive(configuration, AntivirusPortKey, ClamAvOptions.DefaultPort),
            TimeSpan.FromSeconds(ReadPositive(configuration, AntivirusTimeoutKey, ClamAvOptions.DefaultTimeoutSeconds)));
    }

    public const string GifVideoMaxFramesKey = "Media:GifVideo:MaxFrames";
    public const string GifVideoMaxDurationKey = "Media:GifVideo:MaxDurationSeconds";

    /// <summary>
    /// The limits of the conversion of GIFs (ADR-0164); a value that is not a positive whole number stops the host.
    /// </summary>
    public static GifVideoSettings ReadGifVideo(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return new GifVideoSettings(
            ReadPositive(configuration, GifVideoMaxFramesKey, GifVideoSettings.DefaultMaxFrames),
            TimeSpan.FromSeconds(ReadPositive(configuration, GifVideoMaxDurationKey, GifVideoSettings.DefaultMaxDurationSeconds)));
    }

    private static int ReadPositive(IConfiguration configuration, string key, int fallback)
    {
        var value = configuration[key];
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0
            ? number
            : throw new InvalidOperationException($"{key}: '{value}' is not a positive whole number.");
    }

    public const string VideoTranscoderKey = "Media:Video:Transcoder";
    public const string FfmpegPathKey = "Media:Video:FfmpegPath";
    public const string FfprobePathKey = "Media:Video:FfprobePath";
    public const string VideoMaxDurationKey = "Media:Video:MaxDurationSeconds";

    public static VideoTranscoderProvider ReadTranscoder(IConfiguration configuration) =>
        Enum.TryParse<VideoTranscoderProvider>(configuration[VideoTranscoderKey], ignoreCase: true, out var provider)
            ? provider
            : VideoTranscoderProvider.Ffmpeg;

    /// <summary>The limits of transcoding; a duration that is not a positive whole number of seconds stops the host.</summary>
    public static VideoSettings ReadVideo(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var value = configuration[VideoMaxDurationKey];
        if (string.IsNullOrWhiteSpace(value))
        {
            return new VideoSettings(TimeSpan.FromSeconds(VideoSettings.DefaultMaxDurationSeconds));
        }

        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) && seconds > 0
            ? new VideoSettings(TimeSpan.FromSeconds(seconds))
            : throw new InvalidOperationException($"{VideoMaxDurationKey}: '{value}' is not a positive number of seconds.");
    }

    public static FfmpegOptions ReadFfmpeg(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return new FfmpegOptions(
            configuration[FfmpegPathKey] is { Length: > 0 } ffmpeg ? ffmpeg : "ffmpeg",
            configuration[FfprobePathKey] is { Length: > 0 } ffprobe ? ffprobe : "ffprobe");
    }

    // A property computed on each read, so the lists above can take it whatever order the initializers run in.
    private static IReadOnlyList<Setting> Storage =>
    [
        new(ProviderKey, "object storage of media: S3, or InMemory for tests")
        {
            Default = nameof(StorageProvider.S3),
            AllowedValues = Enum.GetNames<StorageProvider>(),
        },
        new(ServiceUrlKey, "S3 endpoint, for example http://localhost:9000 for MinIO") { RequiredWhen = IsS3 },
        new(RegionKey, "S3 signing region") { Default = DefaultRegion },
        new(BucketKey, "S3 bucket of media") { RequiredWhen = IsS3 },
        new(AccessKeyKey, "S3 access key id") { RequiredWhen = IsS3 },
        new(SecretKeyKey, "S3 secret access key") { Secret = true, RequiredWhen = IsS3 },
        new(CreateBucketKey, "create the bucket when it is missing: true for MinIO on a developer's machine")
        {
            Default = "false",
            AllowedValues = ["true", "false"],
        },
    ];

    public static StorageProvider ReadProvider(IConfiguration configuration) =>
        Enum.TryParse<StorageProvider>(configuration[ProviderKey], ignoreCase: true, out var provider)
            ? provider
            : StorageProvider.S3;

    /// <summary>The size limits; a value that is not a positive whole number of bytes stops the host.</summary>
    public static MediaLimits ReadLimits(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var defaults = MediaLimits.Default;
        return new MediaLimits(
            ReadBytes(configuration, ImageMaxBytesKey, defaults.Image),
            ReadBytes(configuration, VideoMaxBytesKey, defaults.Video),
            ReadBytes(configuration, AudioMaxBytesKey, defaults.Audio),
            ReadBytes(configuration, FileMaxBytesKey, defaults.File));
    }

    /// <summary>The S3 bucket and its address; the host has already checked the required ones at start (ADR-0007).</summary>
    public static S3StorageOptions ReadS3(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var url = configuration[ServiceUrlKey];
        if (!Uri.TryCreate(url, UriKind.Absolute, out var serviceUrl))
        {
            throw new InvalidOperationException($"{ServiceUrlKey}: '{url}' is not an absolute URL.");
        }

        return new S3StorageOptions(
            serviceUrl,
            configuration[RegionKey] is { Length: > 0 } region ? region : DefaultRegion,
            configuration[BucketKey]!,
            configuration[AccessKeyKey]!,
            configuration[SecretKeyKey]!,
            string.Equals(configuration[CreateBucketKey], "true", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The address and the signing key and salt of imgproxy (ADR-0037); an address that is not absolute, or a key or
    /// salt that is not hex, stops the host.
    /// </summary>
    public static ImgproxyOptions ReadImages(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var url = configuration[ImagesBaseUrlKey];
        if (!Uri.TryCreate(url, UriKind.Absolute, out var baseUrl) || (baseUrl.Scheme != Uri.UriSchemeHttp && baseUrl.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException($"{ImagesBaseUrlKey}: '{url}' is not an absolute http(s) URL.");
        }

        return new ImgproxyOptions(baseUrl, ReadHex(configuration, ImagesKeyKey), ReadHex(configuration, ImagesSaltKey));
    }

    private static byte[] ReadHex(IConfiguration configuration, string key)
    {
        try
        {
            var bytes = Convert.FromHexString(configuration[key] ?? string.Empty);
            return bytes.Length > 0 ? bytes : throw new FormatException("empty");
        }
        catch (FormatException)
        {
            // The value is a secret: it is not repeated in the message.
            throw new InvalidOperationException($"{key}: the value is not a non-empty hex string.");
        }
    }

    private static bool IsS3(IConfiguration configuration) => ReadProvider(configuration) == StorageProvider.S3;

    private static string Bytes(long value) => value.ToString(CultureInfo.InvariantCulture);

    private static long ReadBytes(IConfiguration configuration, string key, long fallback)
    {
        var value = configuration[key];
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        return long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var bytes) && bytes > 0
            ? bytes
            : throw new InvalidOperationException($"{key}: '{value}' is not a positive number of bytes.");
    }
}
