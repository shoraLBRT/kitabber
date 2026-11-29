namespace Platform.Modules.Media.Loops;

/// <summary>What the structure of a GIF showed (E06-08, ADR-0164).</summary>
/// <param name="Width">The width of the logical screen.</param>
/// <param name="Height">The height of the logical screen.</param>
/// <param name="Frames">The frames whose data is complete.</param>
/// <param name="Duration">One pass of the animation, by the delays of its frames as browsers show them.</param>
public sealed record GifInfo(int Width, int Height, int Frames, TimeSpan Duration)
{
    /// <summary>More than one frame: an animation, which gets a looping video; a single frame stays an image.</summary>
    public bool IsAnimated => Frames > 1;
}

/// <summary>
/// Reads the structure of a GIF without decoding it (E06-08, ADR-0164): the size of the logical screen, the frames (one
/// image descriptor each) and their delays from the graphic control extensions. A delay under
/// <see cref="MinDelayCentiseconds"/> hundredths of a second is shown as <see cref="DefaultDelayCentiseconds"/>, as
/// browsers do. A file cut short counts only its complete frames.
/// </summary>
public static class GifAnimation
{
    /// <summary>A delay below this, in hundredths of a second, is shown as <see cref="DefaultDelayCentiseconds"/>.</summary>
    public const int MinDelayCentiseconds = 2;

    /// <summary>The delay of a frame with none or with a too short one: a tenth of a second.</summary>
    public const int DefaultDelayCentiseconds = 10;

    /// <summary>The byte that opens an extension block.</summary>
    public const int ExtensionIntroducer = 0x21;

    /// <summary>The byte that opens an image descriptor: one frame.</summary>
    public const int ImageSeparator = 0x2C;

    /// <summary>The label of the graphic control extension, which holds the delay of the next frame.</summary>
    public const int GraphicControlLabel = 0xF9;

    /// <summary>The header and the logical screen descriptor, in bytes.</summary>
    public const int ScreenLength = 13;

    /// <summary>An image descriptor after its separator, in bytes.</summary>
    public const int DescriptorLength = 9;

    /// <summary>
    /// The structure of the GIF in <paramref name="gif"/>, read from its current position, stopping once
    /// <paramref name="stopAfterFrames"/> frames are counted; <c>null</c> when it does not start as a GIF.
    /// </summary>
    public static GifInfo? Read(Stream gif, int stopAfterFrames = int.MaxValue)
    {
        ArgumentNullException.ThrowIfNull(gif);
        var buffer = new byte[256];
        if (!ReadExactly(gif, buffer, ScreenLength) || buffer[0] != 'G' || buffer[1] != 'I' || buffer[2] != 'F')
        {
            return null;
        }

        var width = buffer[6] | (buffer[7] << 8);
        var height = buffer[8] | (buffer[9] << 8);
        var frames = 0;
        long centiseconds = 0;
        var delay = -1;
        var complete = (buffer[10] & 0x80) == 0 || Skip(gif, ColorTableLength(buffer[10]));
        while (complete && frames < stopAfterFrames)
        {
            var block = gif.ReadByte();
            if (block == ExtensionIntroducer)
            {
                var label = gif.ReadByte();
                if (label == GraphicControlLabel)
                {
                    var size = gif.ReadByte();
                    if (size < 0 || !ReadExactly(gif, buffer, size))
                    {
                        break;
                    }

                    delay = size >= 3 ? buffer[1] | (buffer[2] << 8) : -1;
                }

                complete = label >= 0 && SkipSubBlocks(gif);
            }
            else if (block == ImageSeparator)
            {
                complete = ReadExactly(gif, buffer, DescriptorLength)
                    && ((buffer[8] & 0x80) == 0 || Skip(gif, ColorTableLength(buffer[8])))
                    && gif.ReadByte() >= 0
                    && SkipSubBlocks(gif);
                if (complete)
                {
                    frames++;
                    centiseconds += delay < MinDelayCentiseconds ? DefaultDelayCentiseconds : delay;
                    delay = -1;
                }
            }
            else
            {
                // The trailer, or anything a GIF cannot have here: the frames counted so far are all there are.
                break;
            }
        }

        return new GifInfo(width, height, frames, TimeSpan.FromMilliseconds(centiseconds * 10));
    }

    private static int ColorTableLength(byte packed) => 3 << ((packed & 0x07) + 1);

    private static bool SkipSubBlocks(Stream gif)
    {
        while (true)
        {
            var size = gif.ReadByte();
            if (size <= 0)
            {
                return size == 0;
            }

            if (!Skip(gif, size))
            {
                return false;
            }
        }
    }

    private static bool Skip(Stream gif, int count)
    {
        if (gif.CanSeek)
        {
            if (gif.Position + count > gif.Length)
            {
                return false;
            }

            gif.Seek(count, SeekOrigin.Current);
            return true;
        }

        var buffer = new byte[Math.Min(count, 4096)];
        while (count > 0)
        {
            var read = gif.Read(buffer, 0, Math.Min(count, buffer.Length));
            if (read <= 0)
            {
                return false;
            }

            count -= read;
        }

        return true;
    }

    private static bool ReadExactly(Stream gif, byte[] buffer, int count) =>
        gif.ReadAtLeast(buffer.AsSpan(0, count), count, throwOnEndOfStream: false) == count;
}
