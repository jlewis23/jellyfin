using System;

namespace MediaBrowser.MediaEncoding.Dvd;

/// <summary>
/// Converts the colours of a program chain's palette.
/// </summary>
internal static class DvdColor
{
    /// <summary>
    /// Converts a colour to RGB.
    /// </summary>
    /// <param name="color">The BT.601 video colour, as 0x00YYCrCb.</param>
    /// <returns>The colour as 0x00RRGGBB.</returns>
    public static uint ToRgb(uint color)
    {
        var y = 1.164 * ((int)((color >> 16) & 0xFF) - 16);
        var cr = (int)((color >> 8) & 0xFF) - 128;
        var cb = (int)(color & 0xFF) - 128;
        return (Channel(y + (1.596 * cr)) << 16)
            | (Channel(y - (0.813 * cr) - (0.391 * cb)) << 8)
            | Channel(y + (2.018 * cb));
    }

    private static uint Channel(double value) => (uint)Math.Clamp(Math.Round(value), 0, 255);
}
