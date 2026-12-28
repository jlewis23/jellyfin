namespace MediaBrowser.MediaEncoding.Dvd;

/// <summary>
/// One entry of the disc's title table.
/// </summary>
/// <param name="TitleNumber">The disc-wide title number.</param>
/// <param name="TitleSetNumber">The title set that holds it.</param>
/// <param name="TitleSetTitle">Its number in that title set.</param>
/// <param name="TitleSetSector">Where the title set starts.</param>
internal sealed record DvdTitleEntry(int TitleNumber, int TitleSetNumber, int TitleSetTitle, long TitleSetSector);
