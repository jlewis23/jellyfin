using System;
using System.Collections.Generic;

namespace MediaBrowser.Model.MediaInfo;

/// <summary>
/// Where a DVD player is on its disc: at a menu, or about to play a title.
/// </summary>
public class DvdMenuState
{
    /// <summary>
    /// Gets or sets the id of the DVD session.
    /// </summary>
    public required string SessionId { get; set; }

    /// <summary>
    /// Gets or sets a number that goes up with each request that has the disc go on. An app that got no answer to one
    /// can send it again with the number it knows, and the disc goes on only once.
    /// </summary>
    public int Number { get; set; }

    /// <summary>
    /// Gets or sets what to show.
    /// </summary>
    public DvdMenuStateType Type { get; set; }

    /// <summary>
    /// Gets or sets the id of the menu screen. The screen's pictures only change when this does.
    /// </summary>
    public string? ScreenId { get; set; }

    /// <summary>
    /// Gets or sets the width that the buttons' positions count in.
    /// </summary>
    public int Width { get; set; }

    /// <summary>
    /// Gets or sets the height that the buttons' positions count in.
    /// </summary>
    public int Height { get; set; }

    /// <summary>
    /// Gets or sets the aspect ratio to show the menu in. DVD pixels aren't square.
    /// </summary>
    public double AspectRatio { get; set; }

    /// <summary>
    /// Gets or sets the menu's buttons.
    /// </summary>
    public IReadOnlyList<DvdMenuButton> Buttons { get; set; } = Array.Empty<DvdMenuButton>();

    /// <summary>
    /// Gets or sets the number of the selected button, counted from 1.
    /// </summary>
    public int SelectedButton { get; set; }

    /// <summary>
    /// Gets or sets the media source to play for a title.
    /// </summary>
    public string? MediaSourceId { get; set; }

    /// <summary>
    /// Gets or sets the number of the title, counted from 1.
    /// </summary>
    public int TitleNumber { get; set; }

    /// <summary>
    /// Gets or sets the playing time of the title.
    /// </summary>
    public long RunTimeTicks { get; set; }

    /// <summary>
    /// Gets or sets where to start the title.
    /// </summary>
    public long StartPositionTicks { get; set; }

    /// <summary>
    /// Gets or sets the index of the audio stream chosen in the disc's menus, or <c>null</c> if none was.
    /// </summary>
    public int? AudioStreamIndex { get; set; }

    /// <summary>
    /// Gets or sets the index of the subtitle stream chosen in the disc's menus, -1 if they turned subtitles off, or
    /// <c>null</c> if they did neither.
    /// </summary>
    public int? SubtitleStreamIndex { get; set; }
}
