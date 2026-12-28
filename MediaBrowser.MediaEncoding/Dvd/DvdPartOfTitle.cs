namespace MediaBrowser.MediaEncoding.Dvd;

/// <summary>
/// Where a chapter starts.
/// </summary>
/// <param name="ProgramChain">The one-based program chain.</param>
/// <param name="Program">The one-based program in it.</param>
internal sealed record DvdPartOfTitle(int ProgramChain, int Program);
