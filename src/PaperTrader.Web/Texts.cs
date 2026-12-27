using System.Globalization;

namespace PaperTrader.Web;

/// <summary>
/// Marker for the translations. The English text is the key, so English needs no file of its own and a missing
/// translation falls back to English. Texts.nl.resx holds the Dutch.
/// </summary>
public sealed class Texts;

public static class Languages
{
    /// <summary>To add a language, add it here and create Texts.{code}.resx. The first one is the default.</summary>
    public static readonly IReadOnlyList<(string Code, string Name)> All = [("en", "English"), ("nl", "Nederlands")];

    public static bool IsCurrent(string code) => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == code;
}
