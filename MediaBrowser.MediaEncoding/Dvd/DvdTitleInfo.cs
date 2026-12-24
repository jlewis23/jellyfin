using System;
using System.Collections.Generic;

namespace MediaBrowser.MediaEncoding.Dvd;

/// <summary>
/// A title of a DVD image (.iso): where its video lies in the image, and what the disc's
/// IFO files say about it.
/// </summary>
public sealed class DvdTitleInfo
{
    /// <summary>
    /// Gets the number of the title, counted from 1 as DVD players count them.
    /// </summary>
    public required int TitleNumber { get; init; }

    /// <summary>
    /// Gets the number of the program chain, if this is only one that the title goes to besides those with its chapters.
    /// </summary>
    public int? ProgramChainNumber { get; init; }

    /// <summary>
    /// Gets the playing time.
    /// </summary>
    public required TimeSpan Duration { get; init; }

    /// <summary>
    /// Gets the start time of each chapter.
    /// </summary>
    public required IReadOnlyList<TimeSpan> Chapters { get; init; }

    /// <summary>
    /// Gets the parts of the title, in playing order.
    /// </summary>
    public required IReadOnlyList<DvdTitlePart> Parts { get; init; }

    /// <summary>
    /// Gets the audio tracks and then the subtitle tracks, in the disc's order.
    /// </summary>
    public required IReadOnlyList<DvdTrackInfo> Tracks { get; init; }

    /// <summary>
    /// Gets the subtitles' sixteen colours, each as 0x00YYCrCb.
    /// </summary>
    public IReadOnlyList<uint> Palette { get; init; } = [];

    /// <summary>
    /// Gets the height of the picture: 480 lines, or 576 on PAL discs.
    /// </summary>
    public int Height { get; init; } = 480;

    /// <summary>
    /// Gets a value indicating whether the title has interleaved cells. A disc interleaves the video of
    /// multiple angles or of seamlessly branching versions, so those parts of the image also hold video
    /// that doesn't belong to this title.
    /// </summary>
    public bool HasInterleavedCells { get; init; }

    /// <summary>
    /// Gets the start time of each cell, by program chain and in playing order.
    /// </summary>
    internal IReadOnlyDictionary<int, TimeSpan[]> CellStarts { get; init; } = new Dictionary<int, TimeSpan[]>();

    /// <summary>
    /// Gets where a cell starts in the title.
    /// </summary>
    /// <param name="programChain">The program chain, counted from 1.</param>
    /// <param name="cell">The cell, counted from 1.</param>
    /// <returns>The start time, or zero if the cell isn't part of the title.</returns>
    internal TimeSpan GetCellStart(int programChain, int cell)
        => CellStarts.TryGetValue(programChain, out var starts) && cell > 0 && cell <= starts.Length ? starts[cell - 1] : TimeSpan.Zero;

    /// <summary>
    /// Finds the cell that plays at a time.
    /// </summary>
    /// <param name="position">The time.</param>
    /// <returns>The program chain and the cell, both counted from 1, or <c>null</c> if the title has none.</returns>
    internal (int ProgramChain, int Cell)? FindCell(TimeSpan position)
    {
        (int ProgramChain, int Cell)? found = null;
        var latest = TimeSpan.MinValue;
        foreach (var (programChain, starts) in CellStarts)
        {
            for (var i = 0; i < starts.Length; i++)
            {
                if (starts[i] <= position && starts[i] > latest)
                {
                    latest = starts[i];
                    found = (programChain, i + 1);
                }
            }
        }

        return found;
    }
}
