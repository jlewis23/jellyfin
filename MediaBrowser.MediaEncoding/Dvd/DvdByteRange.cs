namespace MediaBrowser.MediaEncoding.Dvd;

/// <summary>
/// A run of bytes in a disc image.
/// </summary>
/// <param name="Start">The offset of the first byte.</param>
/// <param name="End">The offset just past the last byte.</param>
public readonly record struct DvdByteRange(long Start, long End);
