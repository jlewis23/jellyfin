namespace MediaBrowser.Model.MediaInfo;

/// <summary>
/// Interface IBlurayExaminer.
/// </summary>
public interface IBlurayExaminer
{
    /// <summary>
    /// Gets the disc info.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <returns>BlurayDiscInfo.</returns>
    BlurayDiscInfo GetDiscInfo(string path);

    /// <summary>
    /// Gets the info of one playlist of a disc image (.iso).
    /// </summary>
    /// <param name="path">The path of the image.</param>
    /// <param name="playlist">The number of the playlist.</param>
    /// <returns>BlurayDiscInfo, without a playlist name if the disc has no such playlist.</returns>
    BlurayDiscInfo GetPlaylistInfo(string path, int playlist);
}
