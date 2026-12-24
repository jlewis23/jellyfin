namespace MediaBrowser.MediaEncoding.DiscMenu;

/// <summary>
/// A language, by the codes that discs know it by.
/// </summary>
/// <param name="TwoLetterCode">The ISO 639-1 code, for DVDs.</param>
/// <param name="ThreeLetterCode">The ISO 639-2/T code, for Blu-rays.</param>
internal sealed record DiscLanguage(string TwoLetterCode, string ThreeLetterCode)
{
    public static DiscLanguage English { get; } = new("en", "eng");
}
