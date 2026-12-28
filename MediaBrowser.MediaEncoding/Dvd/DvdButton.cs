namespace MediaBrowser.MediaEncoding.Dvd;

/// <summary>
/// A menu button.
/// </summary>
/// <param name="Left">The leftmost pixel column.</param>
/// <param name="Top">The topmost pixel row.</param>
/// <param name="Right">The rightmost pixel column.</param>
/// <param name="Bottom">The bottommost pixel row.</param>
/// <param name="ColorTable">The one-based highlight colours, or 0 for none.</param>
/// <param name="ActivatesOnSelect">Whether moving to the button also presses it.</param>
/// <param name="ButtonUp">The button to move to with the up key.</param>
/// <param name="ButtonDown">The button to move to with the down key.</param>
/// <param name="ButtonLeft">The button to move to with the left key.</param>
/// <param name="ButtonRight">The button to move to with the right key.</param>
/// <param name="Command">The command it runs.</param>
internal sealed record DvdButton(
    int Left,
    int Top,
    int Right,
    int Bottom,
    int ColorTable,
    bool ActivatesOnSelect,
    int ButtonUp,
    int ButtonDown,
    int ButtonLeft,
    int ButtonRight,
    DvdCommand Command);
