namespace MediaBrowser.MediaEncoding.Dvd;

/// <summary>
/// The part of the disc a DVD player is in.
/// </summary>
internal enum DvdDomain
{
    /// <summary>
    /// Nothing is playing.
    /// </summary>
    Stopped,

    /// <summary>
    /// The program chain that runs when the disc is inserted.
    /// </summary>
    FirstPlay,

    /// <summary>
    /// The disc's own menus (VMGM).
    /// </summary>
    DiscMenu,

    /// <summary>
    /// A title set's menus (VTSM).
    /// </summary>
    TitleSetMenu,

    /// <summary>
    /// A title.
    /// </summary>
    Title
}
