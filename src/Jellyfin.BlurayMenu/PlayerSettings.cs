namespace Jellyfin.BlurayMenu;

/// <summary>
/// What discs can ask their player about.
/// </summary>
/// <param name="MenuLanguage">The language the viewer prefers for menus, as a three-letter code.</param>
/// <param name="AudioLanguage">The language the viewer prefers for sound.</param>
/// <param name="SubtitleLanguage">The language the viewer prefers for subtitles.</param>
/// <param name="Country">The country the player is in, as a two-letter code.</param>
/// <param name="Region">The region the player is sold in: A, B or C.</param>
internal sealed record PlayerSettings(string MenuLanguage, string AudioLanguage, string SubtitleLanguage, string Country, string Region);
