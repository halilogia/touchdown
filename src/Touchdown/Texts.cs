using System.Globalization;

namespace Touchdown;

/// <summary>The language of the program's own texts and of what the model tells the user.</summary>
public static class Texts
{
    public const string Turkish = "tr", English = "en";
    public static string SystemDefault => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == Turkish ? Turkish : English;

    public static string Language { get; set; } = SystemDefault;
    public static CultureInfo Culture => CultureInfo.GetCultureInfo(Language == Turkish ? "tr-TR" : "en-US");
    public static string ForModel => Language == Turkish ? "Turkish" : "English";

    /// <summary>Both languages sit side by side, so a new text cannot be added in only one of them.</summary>
    public static string T(string turkish, string english) => Language == Turkish ? turkish : english;
}
