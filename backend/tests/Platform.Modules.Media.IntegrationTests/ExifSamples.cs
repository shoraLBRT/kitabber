using System.Buffers.Binary;
using System.Text;
using SkiaSharp;

namespace Platform.Modules.Media.IntegrationTests;

/// <summary>
/// Photos with a location (E06-12, ADR-0182): an EXIF block whose first directory holds the orientation and the
/// pointer to a GPS directory with a latitude, put into real JPEG, PNG and WebP pictures, and an XMP packet that
/// repeats the coordinates.
/// </summary>
public static class ExifSamples
{
    /// <summary>Where the GPS directory and its values begin in <see cref="Tiff"/>; the bytes before it must stay.</summary>
    public const int GpsStart = 38;

    /// <summary>The length of <see cref="Tiff"/>.</summary>
    public const int Length = 92;

    /// <summary>The XMP packet of a phone: the coordinates again, in text.</summary>
    public const string Xmp =
        "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF><rdf:Description exif:GPSLatitude=\"55,45.3512N\" "
        + "exif:GPSLongitude=\"37,37.0021E\"/></rdf:RDF></x:xmpmeta>";

    /// <summary>
    /// A TIFF structure: the first directory has the orientation 6 (turned right) and the GPS pointer; the GPS
    /// directory has the latitude reference <c>N</c> inline and the latitude 55° 45' 21.12" as three rationals.
    /// </summary>
    public static byte[] Tiff(bool littleEndian = true)
    {
        var t = new byte[Length];
        void U16(int offset, int value)
        {
            if (littleEndian)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(t.AsSpan(offset), (ushort)value);
            }
            else
            {
                BinaryPrimitives.WriteUInt16BigEndian(t.AsSpan(offset), (ushort)value);
            }
        }

        void U32(int offset, uint value)
        {
            if (littleEndian)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(t.AsSpan(offset), value);
            }
            else
            {
                BinaryPrimitives.WriteUInt32BigEndian(t.AsSpan(offset), value);
            }
        }

        void Entry(int offset, int tag, int type, uint count)
        {
            U16(offset, tag);
            U16(offset + 2, type);
            U32(offset + 4, count);
        }

        t[0] = t[1] = (byte)(littleEndian ? 'I' : 'M');
        U16(2, 42);
        U32(4, 8);
        U16(8, 2);
        Entry(10, 0x0112, 3, 1);
        U16(18, 6);
        Entry(22, 0x8825, 4, 1);
        U32(30, GpsStart);
        U32(34, 0);
        U16(GpsStart, 2);
        Entry(40, 0x0001, 2, 2);
        t[48] = (byte)'N';
        Entry(52, 0x0002, 5, 3);
        U32(60, 68);
        U32(64, 0);
        uint[] latitude = [55, 1, 45, 1, 2112, 100];
        for (var i = 0; i < latitude.Length; i++)
        {
            U32(68 + (4 * i), latitude[i]);
        }

        return t;
    }

    /// <summary>A real picture of 16 by 12 pixels in <paramref name="format"/>.</summary>
    public static byte[] Picture(SKEncodedImageFormat format)
    {
        using var bitmap = new SKBitmap(16, 12);
        bitmap.Erase(new SKColor(0x40, 0x90, 0x20));
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(format, 90);
        return data.ToArray();
    }

    /// <summary>A real JPEG with <paramref name="tiff"/> as its EXIF block and, when asked, an XMP packet.</summary>
    public static byte[] Jpeg(byte[] tiff, bool withXmp = false)
    {
        var jpeg = Picture(SKEncodedImageFormat.Jpeg);
        using var result = new MemoryStream();
        result.Write(jpeg, 0, 2);
        Segment(result, 0xE1, [.. "Exif\0\0"u8, .. tiff]);
        if (withXmp)
        {
            Segment(result, 0xE1, [.. "http://ns.adobe.com/xap/1.0/\0"u8, .. Encoding.UTF8.GetBytes(Xmp)]);
        }

        result.Write(jpeg, 2, jpeg.Length - 2);
        return result.ToArray();
    }

    /// <summary>A real PNG with <paramref name="tiff"/> as its <c>eXIf</c> chunk and an XMP <c>iTXt</c> chunk.</summary>
    public static byte[] Png(byte[] tiff)
    {
        var png = Pictures.Png(16, 12);
        var ihdrEnd = 8 + 12 + 13;
        using var result = new MemoryStream();
        result.Write(png, 0, ihdrEnd);
        Pictures.Chunk(result, "eXIf", tiff);
        Pictures.Chunk(result, "iTXt", [.. "XML:com.adobe.xmp\0"u8, 0, 0, 0, 0, .. Encoding.UTF8.GetBytes(Xmp)]);
        result.Write(png, ihdrEnd, png.Length - ihdrEnd);
        return result.ToArray();
    }

    /// <summary>
    /// A real extended WebP: <c>VP8X</c> with the EXIF and XMP flags, the picture, then <c>EXIF</c> with
    /// <paramref name="tiff"/> and an odd-sized <c>XMP </c> chunk with its padding byte.
    /// </summary>
    public static byte[] WebP(byte[] tiff)
    {
        var simple = Picture(SKEncodedImageFormat.Webp);
        var picture = simple.AsSpan(12).ToArray();
        var xmp = Encoding.UTF8.GetBytes(Xmp + (Xmp.Length % 2 == 0 ? " " : string.Empty));
        using var body = new MemoryStream();
        body.Write("WEBP"u8);
        var vp8x = new byte[10];
        vp8x[0] = 0x08 | 0x04;
        WriteUInt24(vp8x.AsSpan(4), 16 - 1);
        WriteUInt24(vp8x.AsSpan(7), 12 - 1);
        RiffChunk(body, "VP8X", vp8x);
        body.Write(picture);
        RiffChunk(body, "EXIF", tiff);
        RiffChunk(body, "XMP ", xmp);
        using var result = new MemoryStream();
        result.Write("RIFF"u8);
        Span<byte> size = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(size, (uint)body.Length);
        result.Write(size);
        body.Position = 0;
        body.CopyTo(result);
        return result.ToArray();
    }

    /// <summary>The EXIF TIFF found in <paramref name="image"/> right after <paramref name="marker"/>, or <c>null</c>.</summary>
    public static byte[]? TiffAfter(byte[] image, ReadOnlySpan<byte> marker)
    {
        var at = image.AsSpan().IndexOf(marker);
        return at < 0 || at + marker.Length + Length > image.Length ? null : image.AsSpan(at + marker.Length, Length).ToArray();
    }

    private static void Segment(Stream jpeg, byte marker, byte[] payload)
    {
        jpeg.Write([0xFF, marker, (byte)((payload.Length + 2) >> 8), (byte)((payload.Length + 2) & 0xFF)]);
        jpeg.Write(payload);
    }

    private static void RiffChunk(Stream riff, string type, byte[] data)
    {
        riff.Write(Encoding.ASCII.GetBytes(type));
        Span<byte> size = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(size, (uint)data.Length);
        riff.Write(size);
        riff.Write(data);
        if (data.Length % 2 == 1)
        {
            riff.WriteByte(0);
        }
    }

    private static void WriteUInt24(Span<byte> target, int value)
    {
        target[0] = (byte)value;
        target[1] = (byte)(value >> 8);
        target[2] = (byte)(value >> 16);
    }
}
