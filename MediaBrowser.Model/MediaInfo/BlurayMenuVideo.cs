namespace MediaBrowser.Model.MediaInfo;

/// <summary>
/// The video that a Blu-ray menu wants to show.
/// </summary>
public class BlurayMenuVideo
{
    /// <summary>
    /// Gets or sets a number that goes up with each video that the menu shows. An app that connects again gets the
    /// current video once more, with the same number.
    /// </summary>
    public int Number { get; set; }

    /// <summary>
    /// Gets or sets the media source.
    /// </summary>
    public required string MediaSourceId { get; set; }

    /// <summary>
    /// Gets or sets the playing time.
    /// </summary>
    public long RunTimeTicks { get; set; }

    /// <summary>
    /// Gets or sets where to start.
    /// </summary>
    public long StartPositionTicks { get; set; }

    /// <summary>
    /// Gets or sets where to go on after the end, if the video loops.
    /// </summary>
    public long? LoopPositionTicks { get; set; }

    /// <summary>
    /// Gets or sets the sound that the disc chose, by its settings or by those in its menus.
    /// </summary>
    public int? AudioStreamIndex { get; set; }

    /// <summary>
    /// Gets or sets the subtitles that the disc chose, or -1 if they are off.
    /// </summary>
    public int? SubtitleStreamIndex { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether this is a title to play by itself, such as the movie, and not part
    /// of the menu. The menu waits until it is told that the title ended, or that the viewer wants the menu back.
    /// </summary>
    public bool IsTitle { get; set; }
}
