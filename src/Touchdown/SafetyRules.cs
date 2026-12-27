using System.Globalization;
using System.Text;

namespace Touchdown;

/// <summary>
/// Decides which steps need the user's yes, whatever the model says about them. Not a full guard: a button without
/// a readable name is only caught when the model marks the step as risky.
/// </summary>
public static class SafetyRules
{
    private static readonly string[] RiskyWords =
    [
        "sil", "kaldir", "gonder", "yayinla", "paylas", "satin", "ode", "odeme", "siparisi", "onayla", "gonderi yayinla", "postala",
        "delete", "remove", "erase", "send", "publish", "post", "share", "buy", "purchase", "pay", "order", "checkout", "submit", "tweet", "reply"
    ];
    private static readonly string[] MessageWords = ["mesaj", "message", "yorum", "comment", "yanit", "reply", "e posta", "email", "neler oluyor", "what s happening"];
    private static readonly string[] Terminals = ["cmd", "powershell", "pwsh", "windowsterminal", "conhost", "openconsole", "wt", "mintty", "bash", "wsl"];

    private static readonly string[] PasswordManagers = ["1password", "bitwarden", "keepass", "dashlane", "nordpass", "protonpass", "proton pass", "lastpass", "enpass", "roboform"];

    public static bool IsRiskyButton(string? name) => HasWord(name, RiskyWords);

    /// <summary>Enter in a message box sends it.</summary>
    public static bool SendsOnEnter(string? focusedName) => HasWord(focusedName, MessageWords);

    /// <summary>The agent never types commands: a page could trick it into running one.</summary>
    public static bool IsTerminal(string? processName) => Terminals.Contains((processName ?? "").ToLowerInvariant());

    /// <summary>Only the user works in a password manager.</summary>
    public static bool IsPasswordManager(string? processName) => PasswordManagers.Any(name => (processName ?? "").StartsWith(name, StringComparison.OrdinalIgnoreCase));

    public static bool IsBlockedKey(string keys)
    {
        var parts = keys.ToLowerInvariant().Split('+', StringSplitOptions.TrimEntries);
        return parts.Any(p => p is "win" or "windows" or "meta") && parts.Any(p => p is "r" or "x");
    }

    public static bool IsAllowedAddress(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && (uri.Scheme is "http" or "https");

    private static bool HasWord(string? name, string[] words)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 40) return false;
        var text = $" {Plain(name)} ";
        return words.Any(w => text.Contains($" {w} "));
    }

    private static string Plain(string text)
    {
        var result = new StringBuilder();
        foreach (var c in text.Replace('ı', 'i').Replace('İ', 'i').ToLowerInvariant().Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                result.Append(char.IsLetterOrDigit(c) ? c : ' ');
        return string.Join(' ', result.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
}
