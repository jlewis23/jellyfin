#nullable disable

using System.Collections.Generic;
using MediaBrowser.Model.Entities;

namespace MediaBrowser.Model.MediaInfo;

/// <summary>
/// Represents the result of BDInfo output.
/// </summary>
public class BlurayDiscInfo
{
    /// <summary>
    /// Gets or sets the media streams.
    /// </summary>
    /// <value>The media streams.</value>
    public MediaStream[] MediaStreams { get; set; }

    /// <summary>
    /// Gets or sets the packet ids of the media streams, which tell the streams of a disc apart.
    /// </summary>
    /// <value>The packet id of each media stream.</value>
    public IReadOnlyList<int> StreamPids { get; set; } = [];

    /// <summary>
    /// Gets or sets the packet ids in the order of the playlist, which is how discs number their streams.
    /// </summary>
    /// <value>The packet ids in the order of the playlist.</value>
    public IReadOnlyList<int> PlaylistPids { get; set; } = [];

    /// <summary>
    /// Gets or sets the run time ticks.
    /// </summary>
    /// <value>The run time ticks.</value>
    public long? RunTimeTicks { get; set; }

    /// <summary>
    /// Gets or sets the files.
    /// </summary>
    /// <value>The files.</value>
    public string[] Files { get; set; }

    /// <summary>
    /// Gets or sets the playlist name.
    /// </summary>
    /// <value>The playlist name.</value>
    public string PlaylistName { get; set; }

    /// <summary>
    /// Gets or sets the chapters.
    /// </summary>
    /// <value>The chapters.</value>
    public double[] Chapters { get; set; }

    /// <summary>
    /// Gets or sets the names of the playlist's clips, in the order in which it plays them.
    /// </summary>
    /// <value>The names of the clips.</value>
    public IReadOnlyList<string> ClipNames { get; set; } = [];

    /// <summary>
    /// Gets or sets where a disc image (.iso) holds the playlist's clips.
    /// </summary>
    /// <value>The clips, or none if they can't be played straight from the image.</value>
    public IReadOnlyList<BlurayImageClip> ImageClips { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether this is the movie's playlist for sure, on a disc with decoys that play its
    /// clips in other orders.
    /// </summary>
    /// <value><c>true</c> if it is, or <c>false</c> if it is only the longest.</value>
    public bool IsRecognizedAmongDecoys { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the playlist plays clips over and over, as menus do.
    /// </summary>
    /// <value><c>true</c> if it does.</value>
    public bool HasLoops { get; set; }
}
