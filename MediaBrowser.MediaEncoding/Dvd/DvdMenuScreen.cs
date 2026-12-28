namespace MediaBrowser.MediaEncoding.Dvd;

/// <summary>
/// What a menu cell shows.
/// </summary>
/// <param name="Highlight">The buttons, or <c>null</c> if it has none.</param>
/// <param name="Subpicture">The graphics the buttons are drawn with, or <c>null</c>.</param>
/// <param name="Picture">The bytes of the image that hold the background picture.</param>
internal sealed record DvdMenuScreen(DvdHighlight? Highlight, DvdSubpicture? Subpicture, DvdByteRange Picture);
