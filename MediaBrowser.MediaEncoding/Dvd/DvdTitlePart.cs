using System;

namespace MediaBrowser.MediaEncoding.Dvd;

/// <summary>
/// A part of a DVD title whose video lies in one piece, with timestamps that run on without a jump.
/// </summary>
/// <param name="Range">The bytes of the image that hold the part.</param>
/// <param name="Duration">The part's playing time.</param>
public readonly record struct DvdTitlePart(DvdByteRange Range, TimeSpan Duration);
