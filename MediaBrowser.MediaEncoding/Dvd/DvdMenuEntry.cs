namespace MediaBrowser.MediaEncoding.Dvd;

/// <summary>
/// One program chain of a menu domain.
/// </summary>
/// <param name="IsEntry">Whether a menu jump can land here.</param>
/// <param name="MenuType">The menu it is the entry to: 2 title, 3 root, 4 subpicture, 5 audio, 6 angle, 7 chapter.</param>
/// <param name="ProgramChain">The program chain.</param>
internal sealed record DvdMenuEntry(bool IsEntry, int MenuType, DvdProgramChain ProgramChain);
