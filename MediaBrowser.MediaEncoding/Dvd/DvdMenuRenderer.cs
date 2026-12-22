using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace MediaBrowser.MediaEncoding.Dvd;

/// <summary>
/// Draws a menu's graphics, with one button highlighted, as a PNG to lay over the background picture.
/// </summary>
internal static class DvdMenuRenderer
{
    /// <summary>
    /// The width that menu coordinates count in.
    /// </summary>
    public const int Width = 720;

    /// <summary>
    /// Draws the graphics.
    /// </summary>
    /// <param name="screen">The menu screen.</param>
    /// <param name="palette">The program chain's sixteen colours, each as 0x00YYCrCb.</param>
    /// <param name="height">The menu picture's height.</param>
    /// <param name="button">The highlighted button from one, or 0 for none.</param>
    /// <param name="isPressed">Whether the button is being pressed.</param>
    /// <returns>The PNG file.</returns>
    public static byte[] Render(DvdMenuScreen screen, IReadOnlyList<uint> palette, int height, int button, bool isPressed)
    {
        // Each row starts with PNG's filter type, 0 for none.
        const int Stride = 1 + (Width * 4);
        var rows = new byte[Stride * height];
        if (screen.Subpicture is { } subpicture)
        {
            var normal = GetColors(palette, subpicture.Colors);
            var highlighted = normal;
            var selected = button > 0 && button <= screen.Highlight?.Buttons.Count ? screen.Highlight.Buttons[button - 1] : null;
            if (selected is { ColorTable: > 0 })
            {
                var tables = isPressed ? screen.Highlight!.ActivateColors : screen.Highlight!.SelectColors;
                highlighted = GetColors(palette, tables[selected.ColorTable - 1]);
            }

            for (var row = 0; row < subpicture.Height; row++)
            {
                var y = subpicture.Top + row;
                if (y >= height)
                {
                    break;
                }

                for (var column = 0; column < subpicture.Width; column++)
                {
                    var x = subpicture.Left + column;
                    if (x >= Width)
                    {
                        break;
                    }

                    var isHighlighted = selected is not null && x >= selected.Left && x <= selected.Right && y >= selected.Top && y <= selected.Bottom;
                    var color = (isHighlighted ? highlighted : normal)[subpicture.Pixels[(row * subpicture.Width) + column]];
                    BinaryPrimitives.WriteUInt32BigEndian(rows.AsSpan((y * Stride) + 1 + (x * 4)), color);
                }
            }
        }

        return PngWriter.Encode(rows, Width, height);
    }

    // The four colours as 0xRRGGBBAA.
    private static uint[] GetColors(IReadOnlyList<uint> palette, uint packed)
    {
        var colors = new uint[4];
        for (var i = 0; i < 4; i++)
        {
            var entry = palette[(int)(packed >> (16 + (i * 4))) & 0x0F];
            var alpha = ((packed >> (i * 4)) & 0x0F) * 17;
            colors[i] = (DvdColor.ToRgb(entry) << 8) | alpha;
        }

        return colors;
    }
}
