using System.Collections.Generic;

namespace MediaBrowser.MediaEncoding.Dvd;

/// <summary>
/// The navigation data of a DVD-Video disc: everything its IFO files say.
/// </summary>
internal sealed class DvdDisc
{
    /// <summary>
    /// Gets the program chain that runs when the disc is inserted.
    /// </summary>
    public DvdProgramChain? FirstPlay { get; init; }

    /// <summary>
    /// Gets the regions that the disc isn't for, one bit for each from region 1 in the lowest.
    /// </summary>
    public int ForbiddenRegions { get; init; }

    /// <summary>
    /// Gets the image sector where the disc menu's video starts.
    /// </summary>
    public required long MenuVobSector { get; init; }

    public required bool MenuIsWide { get; init; }

    /// <summary>
    /// Gets the height of the menu picture: 480 lines, or 576 on PAL discs.
    /// </summary>
    public required int MenuHeight { get; init; }

    public required IReadOnlyList<DvdMenuLanguageUnit> Menus { get; init; }

    public required IReadOnlyList<DvdTitleEntry> Titles { get; init; }

    /// <summary>
    /// Gets the readable title sets by number.
    /// </summary>
    public required IReadOnlyDictionary<int, DvdTitleSet> TitleSets { get; init; }
}
