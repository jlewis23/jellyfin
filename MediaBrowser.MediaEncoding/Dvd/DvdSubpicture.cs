using System;
using System.IO;
using static MediaBrowser.MediaEncoding.Dvd.DvdIfo;

namespace MediaBrowser.MediaEncoding.Dvd;

/// <summary>
/// A decoded subpicture: a bitmap of four colours laid over the video.
/// </summary>
internal sealed class DvdSubpicture
{
    private DvdSubpicture(int left, int top, int width, int height, uint colors, byte[] pixels)
    {
        Left = left;
        Top = top;
        Width = width;
        Height = height;
        Colors = colors;
        Pixels = pixels;
    }

    public int Left { get; }

    public int Top { get; }

    public int Width { get; }

    public int Height { get; }

    /// <summary>
    /// Gets the palette entry of each colour in the high 16 bits and its opacity in the low 16 bits, four bits
    /// each, the last colour first. Buttons' highlight colours use the same layout.
    /// </summary>
    public uint Colors { get; }

    /// <summary>
    /// Gets the colour of each pixel, from 0 to 3.
    /// </summary>
    public byte[] Pixels { get; }

    /// <summary>
    /// Decodes a subpicture.
    /// </summary>
    /// <param name="data">The whole subpicture.</param>
    /// <returns>The bitmap, or <c>null</c> if the data is damaged or shows nothing.</returns>
    public static DvdSubpicture? Decode(byte[] data)
    {
        try
        {
            return DecodeCore(data);
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    private static DvdSubpicture? DecodeCore(byte[] data)
    {
        var colors = 0;
        var opacities = 0;
        int left = 0, right = -1, top = 0, bottom = -1;
        int evenLines = -1, oddLines = -1;

        // The control sequences say how to show the bitmap; each names the next, the last one itself.
        var sequence = U16(data, 2);
        while (true)
        {
            var position = sequence + 4;
            var isDone = false;
            while (!isDone)
            {
                var command = U8(data, position++);
                switch (command)
                {
                    case 0x00:
                    case 0x01:
                    case 0x02:
                        break;
                    case 0x03:
                        colors = U16(data, position);
                        position += 2;
                        break;
                    case 0x04:
                        // A later sequence often fades the picture out; keep the most opaque setting.
                        opacities = Math.Max(opacities, U16(data, position));
                        position += 2;
                        break;
                    case 0x05:
                        left = (U8(data, position) << 4) | (U8(data, position + 1) >> 4);
                        right = ((U8(data, position + 1) & 0x0F) << 8) | U8(data, position + 2);
                        top = (U8(data, position + 3) << 4) | (U8(data, position + 4) >> 4);
                        bottom = ((U8(data, position + 4) & 0x0F) << 8) | U8(data, position + 5);
                        position += 6;
                        break;
                    case 0x06:
                        evenLines = U16(data, position);
                        oddLines = U16(data, position + 2);
                        position += 4;
                        break;
                    case 0x07:
                        // Colour changes within the picture; menus don't use them.
                        position += U16(data, position);
                        break;
                    default:
                        isDone = true;
                        break;
                }
            }

            var next = U16(data, sequence + 2);
            if (next <= sequence)
            {
                break;
            }

            sequence = next;
        }

        var width = right - left + 1;
        var height = bottom - top + 1;
        if (width <= 0 || height <= 0 || width > 720 || height > 576 || evenLines < 0)
        {
            return null;
        }

        var pixels = new byte[width * height];
        DecodeField(data, evenLines, pixels, width, height, 0);
        DecodeField(data, oddLines, pixels, width, height, 1);
        return new DvdSubpicture(left, top, width, height, ((uint)colors << 16) | (uint)opacities, pixels);
    }

    // Lines are run-length coded in units of four bits, the even lines first and then the odd ones.
    private static void DecodeField(byte[] data, int offset, byte[] pixels, int width, int height, int firstLine)
    {
        var nibble = offset * 2;
        int Next()
        {
            var value = U8(data, nibble / 2);
            return (nibble++ & 1) == 0 ? value >> 4 : value & 0x0F;
        }

        for (var y = firstLine; y < height; y += 2)
        {
            var x = 0;
            while (x < width)
            {
                var code = Next();
                for (var limit = 0x4; code < limit && limit <= 0x40; limit <<= 2)
                {
                    code = (code << 4) | Next();
                }

                // A run of zero fills the rest of the line.
                var run = code >> 2;
                var length = run == 0 ? width - x : Math.Min(run, width - x);
                pixels.AsSpan((y * width) + x, length).Fill((byte)(code & 3));
                x += length;
            }

            // Each line starts on a whole byte.
            nibble += nibble & 1;
        }
    }
}
