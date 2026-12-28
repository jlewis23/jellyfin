namespace MediaBrowser.MediaEncoding.Dvd;

/// <summary>
/// An audio or subpicture track's attributes.
/// </summary>
/// <param name="CodingMode">The audio coding mode; 0 for subpictures.</param>
/// <param name="Language">The two-letter language code, if given.</param>
/// <param name="CodeExtension">What the track is for, such as commentary.</param>
internal sealed record DvdStreamAttributes(int CodingMode, string? Language, int CodeExtension);
