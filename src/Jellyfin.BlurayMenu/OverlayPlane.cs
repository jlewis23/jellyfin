using System;

namespace Jellyfin.BlurayMenu;

/// <summary>
/// One layer of menu graphics. It remembers which part changed since it was last looked at.
/// </summary>
internal sealed class OverlayPlane
{
    /// <summary>
    /// Initializes a new instance of the <see cref="OverlayPlane"/> class.
    /// </summary>
    /// <param name="width">The width in pixels.</param>
    /// <param name="height">The height in pixels.</param>
    public OverlayPlane(int width, int height)
    {
        Width = width;
        Height = height;
        Pixels = new uint[width * height];
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>
    /// Gets the pixels, each as 0xAARRGGBB.
    /// </summary>
    public uint[] Pixels { get; }

    /// <summary>
    /// Copies a row of pixels to the layer, leaving out what falls outside of it.
    /// </summary>
    /// <param name="x">The leftmost column.</param>
    /// <param name="y">The row.</param>
    /// <param name="row">The pixels.</param>
    public void DrawRow(int x, int y, ReadOnlySpan<uint> row)
    {
        if (y < Height && x < Width)
        {
            row[..Math.Min(row.Length, Width - x)].CopyTo(Pixels.AsSpan((y * Width) + x));
        }
    }

    /// <summary>
    /// Makes an area transparent.
    /// </summary>
    /// <param name="area">The area.</param>
    public void Clear(Area area)
    {
        var clipped = area.Clip(Width, Height);
        for (var y = clipped.Top; y < clipped.Bottom; y++)
        {
            Pixels.AsSpan((y * Width) + clipped.Left, clipped.Width).Clear();
        }
    }

    /// <summary>
    /// Checks whether anything on the layer can be seen.
    /// </summary>
    /// <returns><c>true</c> if something can.</returns>
    public bool HasVisiblePixels()
    {
        // Menus leave faint traces behind when they fade out.
        const int MinVisiblePixels = 64;
        var visible = 0;
        foreach (var pixel in Pixels)
        {
            if (pixel >> 24 > 8 && ++visible == MinVisiblePixels)
            {
                return true;
            }
        }

        return false;
    }
}
