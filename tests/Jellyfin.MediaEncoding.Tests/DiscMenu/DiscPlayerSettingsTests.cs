using System;
using System.Linq;
using Jellyfin.Database.Implementations.Entities;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.MediaEncoding.DiscMenu;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Globalization;
using Moq;
using Xunit;

namespace Jellyfin.MediaEncoding.Tests.DiscMenu;

public class DiscPlayerSettingsTests
{
    private static readonly DiscLanguage _german = new("de", "deu");
    private static readonly DiscLanguage _french = new("fr", "fra");
    private static readonly DiscLanguage _japanese = new("ja", "jpn");

    private static readonly CultureDto[] _cultures =
    [
        new("English", "English", "en", ["eng"]),
        new("German", "German", "de", ["deu", "ger"]),
        new("French", "French", "fr", ["fra", "fre"]),
        new("fr-ca", "French (Canada)", "fr-ca", ["frc"]),
        new("Swiss German", "Swiss German", string.Empty, ["gsw"]),
        new("Japanese", "Japanese", "ja", ["jpn"]),
        new("Norwegian (Nynorsk)", "Norwegian (Nynorsk)", "nn", ["nno"]),
        new("Norwegian (Bokmal)", "Norwegian (Bokmal)", "nb", ["nob"]),
        new("Norwegian", "Norwegian", "no", ["nor"]),
        new("pt-br", "Portuguese (Brazil)", "pt-br", ["pt-br", "por"]),
        new("Chinese", "Chinese", "zh", ["zho", "chi"]),
        new("Chinese (Bilingual)", "Chinese (Bilingual)", "ze", ["ze", "zho", "chi"])
    ];

    [Fact]
    public void Create_NothingKnown_IsAmerican()
    {
        var settings = Create(null, null, null);

        Assert.Equal((DiscLanguage.English, DiscLanguage.English, DiscLanguage.English), GetLanguages(settings));
        Assert.Equal(("US", 1, 'A'), (settings.Country, settings.DvdRegion, settings.BlurayRegion));
    }

    [Fact]
    public void Create_ViewerHasLanguages_UsesThem()
        => Assert.Equal((_french, _japanese, _german), GetLanguages(Create("fr", "jpn", "ger")));

    [Fact]
    public void Create_AppDoesNotSay_TakesMenusInTheLanguageOfTheSubtitles()
        => Assert.Equal((_german, _japanese, _german), GetLanguages(Create(null, "jpn", "ger")));

    [Fact]
    public void Create_OnlyMetadataLanguage_UsesItForAll()
        => Assert.Equal((_german, _german, _german), GetLanguages(Create(null, null, null, new ServerConfiguration { PreferredMetadataLanguage = "de" })));

    [Fact]
    public void Create_OriginalLanguage_IsTheVideos()
        => Assert.Equal((_german, _french, _german), GetLanguages(Create("de", "OriginalLanguage", null, originalLanguage: "fr")));

    [Theory]
    [InlineData("en-us", "en", "eng")]
    [InlineData("de-CH", "de", "deu")]
    [InlineData("pt-br", "pt", "por")]
    [InlineData("fr-ca", "fr", "fra")]
    [InlineData("gsw", "de", "deu")]
    [InlineData("nb", "no", "nor")]
    [InlineData("nn", "no", "nor")]
    [InlineData("ze", "zh", "zho")]
    [InlineData("tlh", "en", "eng")]
    public void Create_LanguageVariant_FindsWhatDiscsKnow(string language, string twoLetterCode, string threeLetterCode)
        => Assert.Equal(new DiscLanguage(twoLetterCode, threeLetterCode), Create(language, null, null).MenuLanguage);

    [Fact]
    public void Create_ViewerPrefersVariants_FindsWhatDiscsKnow()
        => Assert.Equal((_german, _french, new DiscLanguage("no", "nor")), GetLanguages(Create("de", "frc", "nob")));

    [Fact]
    public void Create_ApiKey_HasNoUserToLookUp()
        => Assert.Equal(
            (_german, _german, _german),
            GetLanguages(DiscPlayerSettings.Create(
                "de",
                new Video(),
                Guid.Empty,
                new Mock<IUserManager>(MockBehavior.Strict).Object,
                new ServerConfiguration(),
                CreateLocalizationManager())));

    [Theory]
    [InlineData("US", 1, 'A')]
    [InlineData("jp", 2, 'A')]
    [InlineData("DE", 2, 'B')]
    [InlineData("AU", 4, 'B')]
    [InlineData("BR", 4, 'A')]
    [InlineData("IN", 5, 'C')]
    [InlineData("CN", 6, 'C')]
    public void Create_Country_DecidesRegions(string country, int dvdRegion, char blurayRegion)
    {
        var settings = Create(null, null, null, new ServerConfiguration { MetadataCountryCode = country });

        Assert.Equal((country.ToUpperInvariant(), dvdRegion, blurayRegion), (settings.Country, settings.DvdRegion, settings.BlurayRegion));
    }

    [Fact]
    public void Create_AreaInsteadOfCountry_StillGivesTwoLetters()
        => Assert.Equal("US", Create(null, null, null, new ServerConfiguration { MetadataCountryCode = "419" }).Country);

    private static (DiscLanguage Menu, DiscLanguage Audio, DiscLanguage Subtitles) GetLanguages(DiscPlayerSettings settings)
        => (settings.MenuLanguage, settings.AudioLanguage, settings.SubtitleLanguage);

    private static DiscPlayerSettings Create(string? language, string? audio, string? subtitles, ServerConfiguration? configuration = null, string? originalLanguage = null)
    {
        var user = new User("viewer", "provider", "provider") { AudioLanguagePreference = audio, SubtitleLanguagePreference = subtitles };
        var userManager = new Mock<IUserManager>();
        userManager.Setup(u => u.GetUserById(user.Id)).Returns(user);

        return DiscPlayerSettings.Create(
            language,
            new Video { OriginalLanguage = originalLanguage },
            user.Id,
            userManager.Object,
            configuration ?? new ServerConfiguration { MetadataCountryCode = string.Empty, PreferredMetadataLanguage = string.Empty },
            CreateLocalizationManager());
    }

    private static ILocalizationManager CreateLocalizationManager()
    {
        var localization = new Mock<ILocalizationManager>();
        localization.Setup(l => l.FindLanguageInfo(It.IsAny<string>())).Returns((string code) => _cultures.FirstOrDefault(
            c => code == c.TwoLetterISOLanguageName || c.ThreeLetterISOLanguageNames.Contains(code)));
        return localization.Object;
    }
}
