using System.Globalization;

namespace Touchdown.Speech;

/// <summary>The few words that act at once while a task runs. Everything else goes to the model, so this is not a command list.</summary>
internal static class SpokenWords
{
    private static readonly string[] Stops = ["dur", "durdur", "dur artık", "tamam dur", "hemen dur", "iptal", "iptal et", "vazgeç", "yeter",
        "stop", "stop it", "stop now", "please stop", "okay stop", "cancel", "cancel it", "never mind", "enough"];
    private static readonly string[] Refusals = ["hayır", "yapma", "hayır yapma", "izin verme", "istemiyorum", "no", "don t", "do not", "no don t", "don t do it"];

    private static readonly string[] Resumes = ["devam", "devam et", "devam edebilirsin", "tamam devam", "tamam devam et", "continue", "go on", "resume", "keep going", "okay continue"];

    /// <summary>Only when nothing else was said: "müziği durdur" is an instruction, not a stop.</summary>
    public static bool IsStop(string text) => Stops.Contains(Plain(text));
    public static bool IsResume(string text) => Resumes.Contains(Plain(text));
    public static bool IsRefusal(string text) => Refusals.Contains(Plain(text));

    /// <summary>A single word is more often a cough or somebody else than an instruction.</summary>
    public static bool IsInstruction(string text) => Plain(text).Contains(' ');

    private static string Plain(string text) => string.Join(' ', new string(text.ToLower(CultureInfo.GetCultureInfo("tr-TR"))
        .Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray()).Split(' ', StringSplitOptions.RemoveEmptyEntries));
}
