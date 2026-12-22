using System.Collections.Generic;

namespace MediaBrowser.MediaEncoding.Dvd;

/// <summary>
/// A title set (VTS): its titles, their program chains and its own menus.
/// </summary>
internal sealed class DvdTitleSet
{
    public required int Number { get; init; }

    /// <summary>
    /// Gets the image sector where the menu video starts.
    /// </summary>
    public required long MenuVobSector { get; init; }

    /// <summary>
    /// Gets the image sector where the title video starts.
    /// </summary>
    public required long TitleVobSector { get; init; }

    public required bool MenuIsWide { get; init; }

    /// <summary>
    /// Gets the height of the menu picture: 480 lines, or 576 on PAL discs.
    /// </summary>
    public required int MenuHeight { get; init; }

    public required bool IsWide { get; init; }

    /// <summary>
    /// Gets the height of the titles' picture.
    /// </summary>
    public required int Height { get; init; }

    public required IReadOnlyList<DvdStreamAttributes> Audio { get; init; }

    public required IReadOnlyList<DvdStreamAttributes> Subpictures { get; init; }

    public required IReadOnlyList<DvdMenuLanguageUnit> Menus { get; init; }

    /// <summary>
    /// Gets each title's chapters.
    /// </summary>
    public required IReadOnlyList<IReadOnlyList<DvdPartOfTitle>> Titles { get; init; }

    public required IReadOnlyList<DvdProgramChain> ProgramChains { get; init; }
}
