namespace MediaBrowser.Model.MediaInfo;

/// <summary>
/// What a DVD player has to show.
/// </summary>
public enum DvdMenuStateType
{
    /// <summary>
    /// The disc has stopped.
    /// </summary>
    Stopped = 0,

    /// <summary>
    /// A menu is waiting for the viewer.
    /// </summary>
    Menu = 1,

    /// <summary>
    /// A title should play.
    /// </summary>
    Title = 2
}
