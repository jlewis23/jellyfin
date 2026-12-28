namespace MediaBrowser.MediaEncoding.Dvd;

/// <summary>
/// Where a DVD command sends the player. The first values are the disc's own link sub-instruction codes.
/// </summary>
internal enum DvdLinkKind
{
    None = 0,
    TopCell = 1,
    NextCell = 2,
    PreviousCell = 3,
    TopProgram = 5,
    NextProgram = 6,
    PreviousProgram = 7,
    TopProgramChain = 9,
    NextProgramChain = 10,
    PreviousProgramChain = 11,
    GoUpProgramChain = 12,
    TailProgramChain = 13,
    Resume = 16,
    ProgramChain,
    PartOfTitle,
    Program,
    Cell,
    Exit,
    JumpTitle,
    JumpTitleSetTitle,
    JumpTitleSetPart,
    JumpFirstPlay,
    JumpDiscMenu,
    JumpTitleSetMenu,
    JumpDiscMenuProgramChain,
    CallFirstPlay,
    CallDiscMenu,
    CallTitleSetMenu,
    CallDiscMenuProgramChain
}
