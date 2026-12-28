using System;

namespace MediaBrowser.MediaEncoding.Dvd;

/// <summary>
/// One cell of a program chain: a stretch of video that plays as a unit.
/// </summary>
/// <param name="Category">The cell's category flags.</param>
/// <param name="StillTime">How many seconds to hold the last picture; 255 holds it until the viewer acts.</param>
/// <param name="CommandNumber">The one-based cell command to run after the cell, or 0.</param>
/// <param name="Duration">The playing time.</param>
/// <param name="FirstSector">The first sector, counted from the start of the domain's video.</param>
/// <param name="LastSector">The last sector, counted from the start of the domain's video.</param>
internal sealed record DvdCell(byte Category, int StillTime, int CommandNumber, TimeSpan Duration, long FirstSector, long LastSector)
{
    // Bits 7-6 are the block mode (1: first cell of a block) and bits 5-4 the block type (1: angle block).
    // Players show the first angle, so the other angles' cells are skipped.
    public bool IsOtherAngle => ((Category >> 4) & 3) == 1 && (Category >> 6) != 1;

    public bool IsInterleaved => (Category & 0x04) != 0;

    // The video's timestamps start over at this cell.
    public bool RestartsClock => (Category & 0x02) != 0;
}
