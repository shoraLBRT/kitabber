using System.Buffers.Binary;

namespace Platform.Modules.Media.Images;

/// <summary>
/// Removes where a photo was taken from an uploaded image before its original is stored (E06-12, ADR-0182), without
/// decoding it: the pixels and every other byte stay as they were. In the EXIF block (JPEG <c>APP1</c>, PNG
/// <c>eXIf</c>, WebP <c>EXIF</c>) the GPS directory is emptied in place — its entries and the values they point to
/// become zeros — so the orientation, which imgproxy and the preview turn the picture by, is kept. The XMP packet,
/// which repeats the coordinates in text, is dropped whole. GIF carries no EXIF. A file that cannot be walked is left
/// as it is: the format was already recognised by its header, this only cleans what it can read.
/// </summary>
public static class LocationScrubber
{
    private const ushort _gpsInfoTag = 0x8825;

    private static readonly byte[] _exifHeader = "Exif\0\0"u8.ToArray();
    private static readonly byte[] _xmpHeader = "http://ns.adobe.com/xap/1.0/\0"u8.ToArray();
    private static readonly byte[] _extendedXmpHeader = "http://ns.adobe.com/xmp/extension/\0"u8.ToArray();
    private static readonly byte[] _pngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly byte[] _pngXmpKeyword = "XML:com.adobe.xmp\0"u8.ToArray();

    /// <summary>
    /// The image <paramref name="image"/> without its location, or <c>null</c> when it has none to remove (or is not a
    /// JPEG, PNG or WebP that can be walked).
    /// </summary>
    public static byte[]? Scrub(ReadOnlySpan<byte> image)
    {
        if (image.Length > 3 && image[0] == 0xFF && image[1] == 0xD8)
        {
            return ScrubJpeg(image.ToArray());
        }

        if (image.StartsWith(_pngSignature))
        {
            return ScrubPng(image.ToArray());
        }

        return image.Length > 12 && image.StartsWith("RIFF"u8) && image[8..12].SequenceEqual("WEBP"u8)
            ? ScrubWebP(image.ToArray())
            : null;
    }

    /// <summary>
    /// Empties the GPS directory of the TIFF structure <paramref name="tiff"/> (the body of an EXIF block) in place;
    /// <c>true</c> when it had one with entries.
    /// </summary>
    public static bool ClearGps(Span<byte> tiff)
    {
        if (tiff.Length < 8)
        {
            return false;
        }

        bool little;
        if (tiff[0] == 'I' && tiff[1] == 'I')
        {
            little = true;
        }
        else if (tiff[0] == 'M' && tiff[1] == 'M')
        {
            little = false;
        }
        else
        {
            return false;
        }

        var first = ReadUInt32(tiff, 4, little);
        if (first is not { } ifd || ifd > int.MaxValue || ReadUInt16(tiff, (int)ifd, little) is not { } count)
        {
            return false;
        }

        var cleared = false;
        for (var i = 0; i < count; i++)
        {
            var entry = (int)ifd + 2 + (12 * i);
            if (entry + 12 > tiff.Length)
            {
                break;
            }

            if (ReadUInt16(tiff, entry, little) == _gpsInfoTag && ReadUInt32(tiff, entry + 8, little) is { } gps && gps <= int.MaxValue)
            {
                cleared |= ClearDirectory(tiff, (int)gps, little);
            }
        }

        return cleared;
    }

    // Zeros each entry of the directory at offset and the values stored outside it, then says it has no entries; the
    // pointer to the next directory, read right after the count, now falls on the zeroed first entry: there is none.
    private static bool ClearDirectory(Span<byte> tiff, int offset, bool little)
    {
        if (ReadUInt16(tiff, offset, little) is not { } count || count == 0)
        {
            return false;
        }

        for (var i = 0; i < count; i++)
        {
            var entry = offset + 2 + (12 * i);
            if (entry + 12 > tiff.Length)
            {
                break;
            }

            var size = (long)TypeSize(ReadUInt16(tiff, entry + 2, little) ?? 0) * (ReadUInt32(tiff, entry + 4, little) ?? 0);
            if (size > 4 && ReadUInt32(tiff, entry + 8, little) is { } value && value + size <= tiff.Length)
            {
                tiff.Slice((int)value, (int)size).Clear();
            }

            tiff.Slice(entry, 12).Clear();
        }

        tiff.Slice(offset, 2).Clear();
        return true;
    }

    private static int TypeSize(ushort type) => type switch
    {
        1 or 2 or 6 or 7 => 1,
        3 or 8 => 2,
        4 or 9 or 11 => 4,
        5 or 10 or 12 => 8,
        _ => 0,
    };

    private static ushort? ReadUInt16(ReadOnlySpan<byte> data, int offset, bool little) =>
        offset < 0 || offset + 2 > data.Length
            ? null
            : little ? BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]) : BinaryPrimitives.ReadUInt16BigEndian(data[offset..]);

    private static uint? ReadUInt32(ReadOnlySpan<byte> data, int offset, bool little) =>
        offset < 0 || offset + 4 > data.Length
            ? null
            : little ? BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]) : BinaryPrimitives.ReadUInt32BigEndian(data[offset..]);

    // The segments before the image data: an EXIF APP1 is cleaned in place, an XMP APP1 is left out.
    private static byte[]? ScrubJpeg(byte[] data)
    {
        var dropped = new List<Range>();
        var changed = false;
        var position = 2;
        while (position + 4 <= data.Length && data[position] == 0xFF)
        {
            var marker = data[position + 1];
            if (marker == 0xFF)
            {
                position++;
                continue;
            }

            if (marker is 0xDA or 0xD9)
            {
                break;
            }

            if (marker is >= 0xD0 and <= 0xD7 or 0x01)
            {
                position += 2;
                continue;
            }

            var length = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(position + 2));
            if (length < 2 || position + 2 + length > data.Length)
            {
                break;
            }

            var payload = data.AsSpan(position + 4, length - 2);
            if (marker == 0xE1)
            {
                if (payload.StartsWith(_exifHeader))
                {
                    changed |= ClearGps(payload[_exifHeader.Length..]);
                }
                else if (payload.StartsWith(_xmpHeader) || payload.StartsWith(_extendedXmpHeader))
                {
                    dropped.Add(new Range(position, position + 2 + length));
                }
            }

            position += 2 + length;
        }

        return changed || dropped.Count > 0 ? Without(data, dropped) : null;
    }

    // The chunks before IEND: eXIf is cleaned in place and gets its checksum again, the XMP text chunk is left out.
    private static byte[]? ScrubPng(byte[] data)
    {
        var dropped = new List<Range>();
        var changed = false;
        var position = _pngSignature.Length;
        while (position + 12 <= data.Length)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(position));
            if (length > int.MaxValue - 12 || position + 12 + (long)length > data.Length)
            {
                break;
            }

            var type = data.AsSpan(position + 4, 4);
            var body = data.AsSpan(position + 8, (int)length);
            if (type.SequenceEqual("eXIf"u8) && ClearGps(body))
            {
                BinaryPrimitives.WriteUInt32BigEndian(
                    data.AsSpan(position + 8 + (int)length), Crc32Of(data.AsSpan(position + 4, 4 + (int)length)));
                changed = true;
            }
            else if ((type.SequenceEqual("iTXt"u8) || type.SequenceEqual("tEXt"u8) || type.SequenceEqual("zTXt"u8))
                && body.StartsWith(_pngXmpKeyword))
            {
                dropped.Add(new Range(position, position + 12 + (int)length));
            }
            else if (type.SequenceEqual("IEND"u8))
            {
                break;
            }

            position += 12 + (int)length;
        }

        return changed || dropped.Count > 0 ? Without(data, dropped) : null;
    }

    // The RIFF chunks: EXIF is cleaned in place; XMP is left out, the VP8X flag of it cleared and the RIFF size fixed.
    private static byte[]? ScrubWebP(byte[] data)
    {
        var dropped = new List<Range>();
        var changed = false;
        var vp8x = -1;
        var position = 12;
        while (position + 8 <= data.Length)
        {
            var length = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(position + 4));
            var padded = length + (length & 1);
            if (position + 8 + (long)length > data.Length)
            {
                break;
            }

            var type = data.AsSpan(position, 4);
            var body = data.AsSpan(position + 8, (int)length);
            if (type.SequenceEqual("VP8X"u8))
            {
                vp8x = position + 8;
            }
            else if (type.SequenceEqual("EXIF"u8))
            {
                changed |= ClearGps(body.StartsWith(_exifHeader) ? body[_exifHeader.Length..] : body);
            }
            else if (type.SequenceEqual("XMP "u8))
            {
                dropped.Add(new Range(position, (int)Math.Min(data.Length, position + 8 + padded)));
            }

            position += 8 + (int)padded;
        }

        if (!changed && dropped.Count == 0)
        {
            return null;
        }

        if (dropped.Count > 0 && vp8x >= 0)
        {
            data[vp8x] &= unchecked((byte)~0x04);
        }

        var result = Without(data, dropped);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4), (uint)(result.Length - 8));
        return result;
    }

    // The CRC-32 of a PNG chunk (ISO 3309, as in zlib) over its type and data.
    private static uint Crc32Of(ReadOnlySpan<byte> bytes)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in bytes)
        {
            crc ^= b;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            }
        }

        return ~crc;
    }

    private static byte[] Without(byte[] data, List<Range> dropped)
    {
        if (dropped.Count == 0)
        {
            return data;
        }

        using var result = new MemoryStream(data.Length);
        var start = 0;
        foreach (var range in dropped)
        {
            var (offset, length) = range.GetOffsetAndLength(data.Length);
            result.Write(data, start, offset - start);
            start = offset + length;
        }

        result.Write(data, start, data.Length - start);
        return result.ToArray();
    }
}
