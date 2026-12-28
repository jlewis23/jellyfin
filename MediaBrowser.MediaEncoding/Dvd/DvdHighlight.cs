using System.Collections.Generic;

namespace MediaBrowser.MediaEncoding.Dvd;

/// <summary>
/// The buttons a menu cell shows.
/// </summary>
/// <param name="Buttons">The buttons, numbered from one.</param>
/// <param name="ForcedButton">The button to select when the menu appears, or 0 to keep the player's choice.</param>
/// <param name="SelectColors">The colours and opacities of a selected button, for each colour table.</param>
/// <param name="ActivateColors">The colours and opacities of a pressed button, for each colour table.</param>
/// <param name="StartTime">The video timestamp at which the buttons appear.</param>
internal sealed record DvdHighlight(
    IReadOnlyList<DvdButton> Buttons,
    int ForcedButton,
    IReadOnlyList<uint> SelectColors,
    IReadOnlyList<uint> ActivateColors,
    long StartTime);
