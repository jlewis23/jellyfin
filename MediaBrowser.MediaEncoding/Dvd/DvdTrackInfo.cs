namespace MediaBrowser.MediaEncoding.Dvd;

/// <summary>
/// What a DVD's IFO files say about an audio or subtitle track.
/// </summary>
/// <param name="StreamId">The track's MPEG stream id as ffmpeg numbers it: 0x80 for the first AC-3 track, 0x20 for the first subtitle track.</param>
/// <param name="IsSubtitle">Whether this is a subtitle track.</param>
/// <param name="Language">The two-letter ISO 639-1 language code, or <c>null</c> if the disc doesn't say.</param>
/// <param name="IsCommentary">Whether the track is a commentary.</param>
/// <param name="Number">The number that the disc's commands know the track by, counted from 0 for each kind of track.</param>
public sealed record DvdTrackInfo(int StreamId, bool IsSubtitle, string? Language, bool IsCommentary, int Number);
