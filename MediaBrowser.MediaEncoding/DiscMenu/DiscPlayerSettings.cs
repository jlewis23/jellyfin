using System;
using System.Linq;
using Jellyfin.Extensions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Globalization;

namespace MediaBrowser.MediaEncoding.DiscMenu;

/// <summary>
/// What discs can ask their player about: the viewer's languages, and where the player was sold.
/// </summary>
internal sealed class DiscPlayerSettings
{
    private const string DefaultCountry = "US";

    /// <summary>
    /// Gets the language for menus.
    /// </summary>
    public DiscLanguage MenuLanguage { get; init; } = DiscLanguage.English;

    /// <summary>
    /// Gets the language for sound.
    /// </summary>
    public DiscLanguage AudioLanguage { get; init; } = DiscLanguage.English;

    /// <summary>
    /// Gets the language for subtitles.
    /// </summary>
    public DiscLanguage SubtitleLanguage { get; init; } = DiscLanguage.English;

    /// <summary>
    /// Gets the country, as a two-letter code.
    /// </summary>
    public string Country { get; init; } = DefaultCountry;

    /// <summary>
    /// Gets the country's region for DVDs, from 1 to 6.
    /// </summary>
    public int DvdRegion { get; init; } = 1;

    /// <summary>
    /// Gets the country's region for Blu-rays: A, B or C.
    /// </summary>
    public char BlurayRegion { get; init; } = 'A';

    /// <summary>
    /// Works out the settings for a viewer.
    /// </summary>
    /// <param name="language">The language that the viewer's app is in, or <c>null</c> if it didn't say.</param>
    /// <param name="video">The disc.</param>
    /// <param name="userId">The viewer's id, which is empty for API keys.</param>
    /// <param name="userManager">The user manager.</param>
    /// <param name="configuration">The server's configuration.</param>
    /// <param name="localizationManager">The localization manager.</param>
    /// <returns>The settings.</returns>
    public static DiscPlayerSettings Create(
        string? language,
        Video video,
        Guid userId,
        IUserManager userManager,
        ServerConfiguration configuration,
        ILocalizationManager localizationManager)
    {
        var user = userId.IsEmpty() ? null : userManager.GetUserById(userId);
        var audioPreference = user?.AudioLanguagePreference;
        if (string.Equals(audioPreference, "OriginalLanguage", StringComparison.OrdinalIgnoreCase))
        {
            audioPreference = video.GetInheritedOriginalLanguage();
        }

        var audioLanguage = FindLanguage(audioPreference, localizationManager);
        var subtitleLanguage = FindLanguage(user?.SubtitleLanguagePreference, localizationManager);
        var menuLanguage = FindLanguage(language, localizationManager)
            ?? subtitleLanguage
            ?? audioLanguage
            ?? FindLanguage(configuration.PreferredMetadataLanguage, localizationManager)
            ?? DiscLanguage.English;

        // The server's owner picks the country when setting it up.
        var country = string.IsNullOrEmpty(configuration.MetadataCountryCode) ? DefaultCountry : configuration.MetadataCountryCode.ToUpperInvariant();
        var (dvdRegion, blurayRegion) = GetRegions(country);
        return new DiscPlayerSettings
        {
            MenuLanguage = menuLanguage,
            AudioLanguage = audioLanguage ?? menuLanguage,
            SubtitleLanguage = subtitleLanguage ?? menuLanguage,

            // Jellyfin also knows some larger areas, by number.
            Country = country.Length == 2 ? country : DefaultCountry,
            DvdRegion = dvdRegion,
            BlurayRegion = blurayRegion
        };
    }

    /// <summary>
    /// Gets the regions that a country's discs and players are made for.
    /// </summary>
    /// <param name="country">The country, as one of the codes that Jellyfin knows.</param>
    /// <returns>The region for DVDs and the one for Blu-rays.</returns>
    internal static (int Dvd, char Bluray) GetRegions(string country)
        => country switch
        {
            "CA" or "PR" or "US" => (1, 'A'),
            "JP" => (2, 'A'),

            // Southeast Asia, Korea, Taiwan, Hong Kong and Macao.
            "BN" or "HK" or "ID" or "KH" or "KR" or "LA" or "MO" or "MY" or "PH" or "SG" or "TH" or "TW" or "VN" => (3, 'A'),

            // Latin America and the Caribbean. The numbers stand for the areas as a whole.
            "029" or "419" or "AR" or "BO" or "BR" or "BZ" or "CL" or "CO" or "CR" or "DO" or "EC" or "GT" or "HN"
                or "HT" or "JM" or "MX" or "NI" or "PA" or "PE" or "PY" or "SV" or "TT" or "UY" or "VE" => (4, 'A'),
            "AU" or "NZ" => (4, 'B'),

            // Africa, other than Egypt and South Africa.
            "BW" or "CD" or "CI" or "CM" or "DZ" or "ER" or "ET" or "KE" or "LY" or "MA" or "ML" or "NG" or "RW" or "SN"
                or "SO" or "TN" or "TZ" or "ZW" => (5, 'B'),

            // Eastern Europe, and Central and South Asia.
            "AF" or "BD" or "BY" or "IN" or "KG" or "KZ" or "LK" or "MN" or "MV" or "NP" or "PK" or "RU" or "TJ" or "TM"
                or "UA" or "UZ" => (5, 'C'),
            "MD" => (2, 'C'),
            "CN" => (6, 'C'),

            // The rest of Europe, the Middle East, Egypt and South Africa.
            _ => (2, 'B')
        };

    private static DiscLanguage? FindLanguage(string? language, ILocalizationManager localizationManager)
    {
        if (string.IsNullOrEmpty(language))
        {
            return null;
        }

        // Regional variants are listed under codes such as "pt-br", if at all.
        var culture = localizationManager.FindLanguageInfo(language) ?? localizationManager.FindLanguageInfo(language.Split('-')[0]);

        // Discs know these languages, but not their variants: Canadian French, Swiss German, Nynorsk and Bokmal, and
        // bilingual Chinese.
        culture = culture?.ThreeLetterISOLanguageName switch
        {
            "frc" => localizationManager.FindLanguageInfo("fr"),
            "gsw" => localizationManager.FindLanguageInfo("de"),
            "nno" or "nob" => localizationManager.FindLanguageInfo("no"),
            "ze" => localizationManager.FindLanguageInfo("zh"),
            _ => culture
        };

        return culture?.ThreeLetterISOLanguageNames.FirstOrDefault(n => n.Length == 3) is { } threeLetterCode
            ? new DiscLanguage(
                culture.TwoLetterISOLanguageName.Length >= 2 ? culture.TwoLetterISOLanguageName[..2] : DiscLanguage.English.TwoLetterCode,
                threeLetterCode)
            : null;
    }
}
