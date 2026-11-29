using System.Text;

namespace Platform.Modules.Media.Uploads;

/// <summary>What a media file is (FR-MEDIA): each kind has its own size limit.</summary>
public enum MediaKind
{
    Image = 1,
    Video = 2,
    Audio = 3,

    /// <summary>An attached file that is neither an image, a video nor audio.</summary>
    File = 4,
}

/// <summary>A file format the platform accepts.</summary>
/// <param name="ContentType">The MIME type the original is stored and served with.</param>
/// <param name="Kind">The kind, which picks the size limit.</param>
/// <param name="Extensions">The file name extensions of the format, lower case without the dot; the first is the usual one.</param>
public sealed record FileFormat(string ContentType, MediaKind Kind, IReadOnlyList<string> Extensions);

/// <summary>
/// The accepted formats and their recognition by content (ADR-0030): the leading bytes of the file, its signature,
/// decide what it is; the name and the declared Content-Type do not. A file whose bytes match no format here is not
/// accepted at all.
/// </summary>
public static class FileFormats
{
    /// <summary>How many leading bytes <see cref="Detect"/> needs to recognise every format.</summary>
    public const int HeaderLength = 64;

    public static readonly FileFormat Jpeg = new("image/jpeg", MediaKind.Image, ["jpg", "jpeg", "jfif"]);
    public static readonly FileFormat Png = new("image/png", MediaKind.Image, ["png"]);
    public static readonly FileFormat Gif = new("image/gif", MediaKind.Image, ["gif"]);
    public static readonly FileFormat WebP = new("image/webp", MediaKind.Image, ["webp"]);
    public static readonly FileFormat Mp4 = new("video/mp4", MediaKind.Video, ["mp4", "m4v"]);
    public static readonly FileFormat QuickTime = new("video/quicktime", MediaKind.Video, ["mov", "qt"]);
    public static readonly FileFormat WebM = new("video/webm", MediaKind.Video, ["webm"]);
    public static readonly FileFormat Mp3 = new("audio/mpeg", MediaKind.Audio, ["mp3"]);
    public static readonly FileFormat M4a = new("audio/mp4", MediaKind.Audio, ["m4a"]);
    public static readonly FileFormat Ogg = new("audio/ogg", MediaKind.Audio, ["ogg", "oga", "opus"]);
    public static readonly FileFormat Wav = new("audio/wav", MediaKind.Audio, ["wav"]);
    public static readonly FileFormat Flac = new("audio/flac", MediaKind.Audio, ["flac"]);
    public static readonly FileFormat Pdf = new("application/pdf", MediaKind.File, ["pdf"]);

    // The attached files of the «Файл» block (E05-18, ADR-0158): documents and archives, never a page, a script or a
    // program. A ZIP container is told apart by the name's extension (an office document is a ZIP inside), plain text
    // by having no signature and no binary bytes; anything else a ZIP could be (a .jar, an .apk) is refused.
    public static readonly FileFormat Text = new("text/plain", MediaKind.File, ["txt"]);
    public static readonly FileFormat Zip = new("application/zip", MediaKind.File, ["zip"]);
    public static readonly FileFormat SevenZip = new("application/x-7z-compressed", MediaKind.File, ["7z"]);
    public static readonly FileFormat Docx =
        new("application/vnd.openxmlformats-officedocument.wordprocessingml.document", MediaKind.File, ["docx"]);
    public static readonly FileFormat Xlsx =
        new("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", MediaKind.File, ["xlsx"]);
    public static readonly FileFormat Pptx =
        new("application/vnd.openxmlformats-officedocument.presentationml.presentation", MediaKind.File, ["pptx"]);
    public static readonly FileFormat Odt = new("application/vnd.oasis.opendocument.text", MediaKind.File, ["odt"]);
    public static readonly FileFormat Ods = new("application/vnd.oasis.opendocument.spreadsheet", MediaKind.File, ["ods"]);
    public static readonly FileFormat Odp = new("application/vnd.oasis.opendocument.presentation", MediaKind.File, ["odp"]);
    public static readonly FileFormat Epub = new("application/epub+zip", MediaKind.File, ["epub"]);

    /// <summary>Every accepted format.</summary>
    public static IReadOnlyList<FileFormat> All { get; } =
    [
        Jpeg, Png, Gif, WebP, Mp4, QuickTime, WebM, Mp3, M4a, Ogg, Wav, Flac, Pdf,
        Text, Zip, SevenZip, Docx, Xlsx, Pptx, Odt, Ods, Odp, Epub,
    ];

    // The formats that are a ZIP container inside, told apart by the name's extension.
    private static readonly FileFormat[] _zipBased = [Docx, Xlsx, Pptx, Odt, Ods, Odp, Epub];

    /// <summary>
    /// The format of a file by its first <see cref="HeaderLength"/> bytes (or all of a shorter file) and, for the
    /// formats the bytes alone do not tell apart (ADR-0158), the <paramref name="extension"/> of its name: a ZIP named
    /// <c>.docx</c> is a Word document, bytes without a signature and without binary bytes named <c>.txt</c> are plain
    /// text. <c>null</c> when none matches.
    /// </summary>
    public static FileFormat? Detect(ReadOnlySpan<byte> header, string? extension)
    {
        var format = Detect(header);
        if (format == Zip && extension is not null)
        {
            return _zipBased.FirstOrDefault(f => HasExtension(f, extension)) ?? Zip;
        }

        return format is null && extension is not null && HasExtension(Text, extension) && IsText(header) ? Text : format;
    }

    /// <summary>The format of a file by its first <see cref="HeaderLength"/> bytes (or all of a shorter file); <c>null</c> when none matches.</summary>
    public static FileFormat? Detect(ReadOnlySpan<byte> header)
    {
        if (header.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]))
        {
            return Jpeg;
        }

        if (header.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
        {
            return Png;
        }

        if (header.StartsWith("GIF87a"u8) || header.StartsWith("GIF89a"u8))
        {
            return Gif;
        }

        if (header.Length >= 12 && header.StartsWith("RIFF"u8))
        {
            var form = header.Slice(8, 4);
            return form.SequenceEqual("WEBP"u8) ? WebP : form.SequenceEqual("WAVE"u8) ? Wav : null;
        }

        if (header.Length >= 12 && header.Slice(4, 4).SequenceEqual("ftyp"u8))
        {
            return IsoBrand(header.Slice(8, 4));
        }

        if (header.StartsWith((ReadOnlySpan<byte>)[0x1A, 0x45, 0xDF, 0xA3]))
        {
            // Matroska and WebM share the EBML header; only the DocType "webm" is accepted.
            return header.IndexOf("webm"u8) >= 0 ? WebM : null;
        }

        if (header.StartsWith("ID3"u8) || IsMpegAudioFrame(header))
        {
            return Mp3;
        }

        if (header.StartsWith("OggS"u8))
        {
            return Ogg;
        }

        if (header.StartsWith("fLaC"u8))
        {
            return Flac;
        }

        if (header.StartsWith((ReadOnlySpan<byte>)[0x50, 0x4B, 0x03, 0x04]))
        {
            return Zip;
        }

        if (header.StartsWith((ReadOnlySpan<byte>)[0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C]))
        {
            return SevenZip;
        }

        return header.StartsWith("%PDF-"u8) ? Pdf : null;
    }

    /// <summary>
    /// Whether the bytes read as text: UTF-8 (a sequence cut at the end of the header is fine) without NUL and other
    /// control characters but tab, line breaks and form feed.
    /// </summary>
    public static bool IsText(ReadOnlySpan<byte> header)
    {
        if (header.IsEmpty)
        {
            return false;
        }

        foreach (var b in header)
        {
            if (b < 0x20 && b is not (0x09 or 0x0A or 0x0D or 0x0C))
            {
                return false;
            }
        }

        // A multi-byte sequence the header cut in two is no reason to refuse: only the complete part is decoded.
        var end = header.Length;
        for (var back = 1; back <= Math.Min(3, header.Length); back++)
        {
            var b = header[^back];
            if ((b & 0xC0) == 0xC0)
            {
                var need = (b & 0xE0) == 0xC0 ? 2 : (b & 0xF0) == 0xE0 ? 3 : 4;
                if (need > back)
                {
                    end = header.Length - back;
                }

                break;
            }

            if ((b & 0x80) == 0)
            {
                break;
            }
        }

        return System.Text.Unicode.Utf8.IsValid(header[..end]);
    }

    /// <summary>Whether <paramref name="extension"/> (with or without the dot, any case) belongs to <paramref name="format"/>.</summary>
    public static bool HasExtension(FileFormat format, string extension)
    {
        ArgumentNullException.ThrowIfNull(format);
        var bare = extension.TrimStart('.');
        return format.Extensions.Any(e => string.Equals(e, bare, StringComparison.OrdinalIgnoreCase));
    }

    // The major brand of an ISO base media file (MP4, MOV, M4A): bytes 8..11 after the "ftyp" box type.
    private static FileFormat? IsoBrand(ReadOnlySpan<byte> brand) => Encoding.ASCII.GetString(brand) switch
    {
        "qt  " => QuickTime,
        "M4A " or "M4B " => M4a,
        "isom" or "iso2" or "iso3" or "iso4" or "iso5" or "iso6" or "mp41" or "mp42" or "avc1" or "M4V " or "M4VH"
            or "M4VP" or "MSNV" or "dash" or "mmp4" => Mp4,
        _ => null,
    };

    // An MPEG audio frame without an ID3 tag: 11 sync bits, then a version and a layer that are not "reserved".
    private static bool IsMpegAudioFrame(ReadOnlySpan<byte> header) =>
        header.Length >= 2
        && header[0] == 0xFF
        && (header[1] & 0xE0) == 0xE0
        && (header[1] & 0x18) != 0x08
        && (header[1] & 0x06) != 0x00;
}
