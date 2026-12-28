using System.Globalization;

namespace Touchdown.Speech;

/// <summary>The few words that act at once while a task runs. Everything else goes to the model, so this is not a command list.</summary>
internal static class SpokenWords
{
    private static readonly string[] Stops = ["dur", "durdur", "dur artık", "tamam dur", "hemen dur", "iptal", "iptal et", "vazgeç", "yeter",
        "stop", "stop it", "stop now", "please stop", "okay stop", "cancel", "cancel it", "never mind", "enough"];
    private static readonly string[] Refusals = ["hayır", "yapma", "hayır yapma", "izin verme", "istemiyorum", "no", "don t", "do not", "no don t", "don t do it"];

    // Without "tamam" and "okay": people say them all the time without meaning the question.
    private static readonly string[] Approvals = ["evet", "evet yap", "evet izin ver", "izin ver", "izin veriyorum", "onayla", "onaylıyorum",
        "yes", "yes do it", "yes please", "allow", "allow it", "approve", "go ahead", "yes go ahead"];

    /// <summary>Only when nothing else was said: "müziği durdur" is an instruction, not a stop.</summary>
    public static bool IsStop(string text) => Stops.Contains(Plain(text));
    public static bool IsRefusal(string text) => Refusals.Contains(Plain(text));

    public static bool IsApproval(string text) => Approvals.Contains(Plain(text));

    /// <summary>A single word is more often a cough or somebody else than an instruction when idle.</summary>
    public static bool IsInstruction(string text) => Plain(text).Contains(' ');

    /// <summary>While a task is actively running, a single meaningful word (e.g. "bekle", "kaydır", "kapat") can steer it.</summary>
    public static bool IsSteering(string text) => Plain(text).Length >= 4;

    private static string Plain(string text) => string.Join(' ', new string(text.ToLower(CultureInfo.GetCultureInfo("tr-TR"))
        .Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray()).Split(' ', StringSplitOptions.RemoveEmptyEntries));
}
