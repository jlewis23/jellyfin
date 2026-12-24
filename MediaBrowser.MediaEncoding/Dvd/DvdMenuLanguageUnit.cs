using System.Collections.Generic;

namespace MediaBrowser.MediaEncoding.Dvd;

/// <summary>
/// A menu domain's program chains in one language.
/// </summary>
/// <param name="Language">The two-letter language code, if given.</param>
/// <param name="Entries">The program chains, numbered from one.</param>
internal sealed record DvdMenuLanguageUnit(string? Language, IReadOnlyList<DvdMenuEntry> Entries);
