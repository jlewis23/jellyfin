using System;

namespace MediaBrowser.MediaEncoding.Dvd;

/// <summary>
/// A place where the DVD player has something to show: a menu waiting for the viewer, or a title to play.
/// </summary>
/// <param name="Domain">The part of the disc.</param>
/// <param name="TitleSetNumber">The title set, or 0 for the disc's own menus.</param>
/// <param name="ProgramChainNumber">The one-based program chain.</param>
/// <param name="CellNumber">The one-based cell.</param>
/// <param name="ProgramChain">The program chain.</param>
/// <param name="VobSector">The image sector that the program chain's cells count from.</param>
/// <param name="TitleNumber">The disc-wide title number, when a title should play.</param>
/// <param name="ResumePosition">Where in the title to resume, if it was interrupted.</param>
internal sealed record DvdStop(
    DvdDomain Domain,
    int TitleSetNumber,
    int ProgramChainNumber,
    int CellNumber,
    DvdProgramChain? ProgramChain,
    long VobSector,
    int TitleNumber,
    TimeSpan? ResumePosition)
{
    public static DvdStop Stopped { get; } = new(DvdDomain.Stopped, 0, 0, 0, null, 0, 0, null);

    public bool IsMenu => Domain is DvdDomain.DiscMenu or DvdDomain.TitleSetMenu;

    public DvdCell? Cell => ProgramChain is null || CellNumber < 1 || CellNumber > ProgramChain.Cells.Count ? null : ProgramChain.Cells[CellNumber - 1];
}
