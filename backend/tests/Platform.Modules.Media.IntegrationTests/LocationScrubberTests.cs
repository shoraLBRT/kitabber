using System.Buffers.Binary;
using System.Text;
using Platform.Modules.Media.Images;
using SkiaSharp;

namespace Platform.Modules.Media.IntegrationTests;

/// <summary>
/// E06-12 (ADR-0182): a photo loses where it was taken — the GPS directory of its EXIF and its XMP packet — and keeps
/// its orientation, its pixels and its format; anything the scrubber cannot walk is left as it was.
/// </summary>
public sealed class LocationScrubberTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheGpsDirectoryIsEmptiedAndTheOrientationKept(bool littleEndian)
    {
        var tiff = ExifSamples.Tiff(littleEndian);
        var before = tiff.ToArray();

        Assert.True(LocationScrubber.ClearGps(tiff));

        AssertWithoutGps(before, tiff);
        Assert.False(LocationScrubber.ClearGps(tiff));
    }

    [Fact]
    public void AJpegLosesItsLocationInPlaceAndStillDecodes()
    {
        var jpeg = ExifSamples.Jpeg(ExifSamples.Tiff());

        var scrubbed = LocationScrubber.Scrub(jpeg);

        Assert.NotNull(scrubbed);
        Assert.Equal(jpeg.Length, scrubbed.Length);
        AssertWithoutGps(ExifSamples.Tiff(), ExifSamples.TiffAfter(scrubbed, "Exif\0\0"u8)!);
        AssertDecodes(scrubbed, SKEncodedImageFormat.Jpeg);
    }

    [Fact]
    public void TheXmpPacketOfAJpegIsLeftOut()
    {
        var jpeg = ExifSamples.Jpeg(ExifSamples.Tiff(), withXmp: true);

        var scrubbed = LocationScrubber.Scrub(jpeg);

        Assert.NotNull(scrubbed);
        Assert.DoesNotContain("GPSLatitude", Encoding.Latin1.GetString(scrubbed), StringComparison.Ordinal);
        Assert.DoesNotContain("ns.adobe.com", Encoding.Latin1.GetString(scrubbed), StringComparison.Ordinal);
        AssertDecodes(scrubbed, SKEncodedImageFormat.Jpeg);
    }

    [Fact]
    public void APngLosesItsLocationAndItsChunksStayValid()
    {
        var png = ExifSamples.Png(ExifSamples.Tiff());

        var scrubbed = LocationScrubber.Scrub(png);

        Assert.NotNull(scrubbed);
        AssertWithoutGps(ExifSamples.Tiff(), ExifSamples.TiffAfter(scrubbed, "eXIf"u8)!);
        Assert.DoesNotContain("GPSLatitude", Encoding.Latin1.GetString(scrubbed), StringComparison.Ordinal);
        for (var position = 8; position < scrubbed.Length;)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(scrubbed.AsSpan(position));
            var crc = BinaryPrimitives.ReadUInt32BigEndian(scrubbed.AsSpan(position + 8 + length));
            Assert.Equal(Pictures.Crc32(scrubbed.AsSpan(position + 4, 4 + length).ToArray()), crc);
            position += 12 + length;
        }

        AssertDecodes(scrubbed, SKEncodedImageFormat.Png);
    }

    [Fact]
    public void AWebPLosesItsLocationAndItsXmpFlagWithACorrectSize()
    {
        var webp = ExifSamples.WebP(ExifSamples.Tiff());

        var scrubbed = LocationScrubber.Scrub(webp);

        Assert.NotNull(scrubbed);
        AssertWithoutGps(ExifSamples.Tiff(), ExifSamples.TiffAfter(scrubbed, [.. "EXIF"u8, ExifSamples.Length, 0, 0, 0])!);
        Assert.DoesNotContain("GPSLatitude", Encoding.Latin1.GetString(scrubbed), StringComparison.Ordinal);
        Assert.Equal(scrubbed.Length - 8, BinaryPrimitives.ReadInt32LittleEndian(scrubbed.AsSpan(4)));
        Assert.Equal(0x08, scrubbed[20]);
        AssertDecodes(scrubbed, SKEncodedImageFormat.Webp);
    }

    [Theory]
    [InlineData(SKEncodedImageFormat.Jpeg)]
    [InlineData(SKEncodedImageFormat.Png)]
    [InlineData(SKEncodedImageFormat.Webp)]
    public void APictureWithoutALocationIsLeftAsItIs(SKEncodedImageFormat format) =>
        Assert.Null(LocationScrubber.Scrub(ExifSamples.Picture(format)));

    [Fact]
    public void WhatCannotBeWalkedIsLeftAsItIs()
    {
        Assert.Null(LocationScrubber.Scrub(SampleFiles.Jpeg(300)));
        Assert.Null(LocationScrubber.Scrub(SampleFiles.Gif(300)));
        Assert.Null(LocationScrubber.Scrub(SampleFiles.WebP(300)));
        Assert.Null(LocationScrubber.Scrub([]));

        // A GPS pointer and value offsets far outside the block are skipped, never followed.
        var broken = ExifSamples.Tiff();
        BinaryPrimitives.WriteUInt32LittleEndian(broken.AsSpan(30), 0xFFFFFF00);
        Assert.False(LocationScrubber.ClearGps(broken));
        var outside = ExifSamples.Tiff();
        BinaryPrimitives.WriteUInt32LittleEndian(outside.AsSpan(60), 0x7FFFFFF0);
        Assert.True(LocationScrubber.ClearGps(outside));
        var jpeg = ExifSamples.Jpeg(ExifSamples.Tiff());
        Assert.Null(LocationScrubber.Scrub(jpeg.AsSpan(0, 40)));
    }

    private static void AssertWithoutGps(byte[] before, byte[] after)
    {
        Assert.Equal(before.AsSpan(0, ExifSamples.GpsStart).ToArray(), after.AsSpan(0, ExifSamples.GpsStart).ToArray());
        Assert.All(after.AsSpan(ExifSamples.GpsStart).ToArray(), b => Assert.Equal(0, b));
    }

    private static void AssertDecodes(byte[] image, SKEncodedImageFormat format)
    {
        using var codec = SKCodec.Create(new SKMemoryStream(image));
        Assert.NotNull(codec);
        Assert.Equal(format, codec.EncodedFormat);
        using var bitmap = SKBitmap.Decode(image);
        Assert.Equal((16, 12), (bitmap.Width, bitmap.Height));
    }
}
