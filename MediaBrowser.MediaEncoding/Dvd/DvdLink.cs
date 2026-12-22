namespace MediaBrowser.MediaEncoding.Dvd;

/// <summary>
/// A jump requested by a DVD command.
/// </summary>
/// <param name="Kind">The kind of jump.</param>
/// <param name="Target">What to jump to.</param>
/// <param name="Second">A second target, such as the chapter of a title, or the cell to resume at.</param>
/// <param name="Third">A third target: the menu of a title set.</param>
/// <param name="Button">The button to highlight afterwards, or 0.</param>
internal readonly record struct DvdLink(DvdLinkKind Kind, int Target = 0, int Second = 0, int Third = 0, int Button = 0);
