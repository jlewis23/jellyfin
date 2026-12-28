namespace MediaBrowser.Model.MediaInfo;

/// <summary>
/// A button of a DVD menu.
/// </summary>
public class DvdMenuButton
{
    /// <summary>
    /// Gets or sets the leftmost pixel column.
    /// </summary>
    public int Left { get; set; }

    /// <summary>
    /// Gets or sets the topmost pixel row.
    /// </summary>
    public int Top { get; set; }

    /// <summary>
    /// Gets or sets the width in pixels.
    /// </summary>
    public int Width { get; set; }

    /// <summary>
    /// Gets or sets the height in pixels.
    /// </summary>
    public int Height { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether moving to the button also presses it.
    /// </summary>
    public bool PressOnSelect { get; set; }

    /// <summary>
    /// Gets or sets the number of the button above, counted from 1.
    /// </summary>
    public int ButtonUp { get; set; }

    /// <summary>
    /// Gets or sets the number of the button below, counted from 1.
    /// </summary>
    public int ButtonDown { get; set; }

    /// <summary>
    /// Gets or sets the number of the button to the left, counted from 1.
    /// </summary>
    public int ButtonLeft { get; set; }

    /// <summary>
    /// Gets or sets the number of the button to the right, counted from 1.
    /// </summary>
    public int ButtonRight { get; set; }
}
