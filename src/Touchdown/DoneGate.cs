using System.Globalization;
using System.Text;

namespace Touchdown;

/// <summary>
/// Checks whether the model's actions revealed a new commit/confirm button (e.g. Confirm, Send, Delete, Onayla, Gönder)
/// that has not yet been pressed, raising each button title at most once per run.
/// </summary>
public sealed class DoneGate
{
    private const int MaxNewButtons = 6;

    private static readonly HashSet<string> ButtonKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        "Button", "Hyperlink", "MenuItem"
    };

    private static readonly string[] NormalizedCommitPhrases =
    [
        "confirm", "send", "submit", "delete", "pay", "buy", "save", "post", "publish", "apply", "ok", "yes",
        "onayla", "gonder", "sil", "ode", "satin al", "kaydet", "yayinla", "uygula", "tamam", "evet"
    ];

    private readonly HashSet<(string Kind, string Name)> _known = [];
    private readonly HashSet<string> _raised = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _unpressed = [];
    private bool _hasBaseline;

    /// <summary>Records elements the model has seen. The first call only establishes the baseline without flagging anything.</summary>
    public void Saw(IReadOnlyList<ScreenElement> elements)
    {
        if (!_hasBaseline)
        {
            foreach (var element in elements)
                _known.Add(KeyOf(element));
            _hasBaseline = true;
            return;
        }

        var newlyAppearedButtons = elements
            .Where(e => IsButton(e) && !string.IsNullOrWhiteSpace(e.Name) && !_known.Contains(KeyOf(e)))
            .ToList();

        if (newlyAppearedButtons.Count <= MaxNewButtons)
        {
            foreach (var button in newlyAppearedButtons)
            {
                if (IsCommitButton(button.Name) && !_unpressed.Contains(button.Name, StringComparer.OrdinalIgnoreCase))
                    _unpressed.Add(button.Name);
            }
        }

        foreach (var element in elements)
            _known.Add(KeyOf(element));
    }

    /// <summary>Marks elements pressed by the model's actions so they are not reported as left unpressed.</summary>
    public void Pressed(IEnumerable<ScreenElement> elements)
    {
        foreach (var element in elements)
        {
            _known.Add(KeyOf(element));
            _unpressed.RemoveAll(name => string.Equals(name, element.Name, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>
    /// Returns a concrete English hint for the model when a newly appeared commit/confirm button remains unpressed,
    /// or <c>null</c> when none applies. Each button title triggers at most once per run.
    /// </summary>
    public string? CheckLeftUnpressed(IReadOnlyList<ScreenElement> after)
    {
        if (!_hasBaseline)
            return null;

        var newlyAppearedButtons = after
            .Where(e => IsButton(e) && !string.IsNullOrWhiteSpace(e.Name) && !_known.Contains(KeyOf(e)))
            .ToList();

        if (newlyAppearedButtons.Count <= MaxNewButtons)
        {
            foreach (var button in newlyAppearedButtons)
            {
                if (IsCommitButton(button.Name) && !_unpressed.Contains(button.Name, StringComparer.OrdinalIgnoreCase))
                    _unpressed.Add(button.Name);
            }
        }

        foreach (var element in after)
            _known.Add(KeyOf(element));

        var waiting = _unpressed
            .Where(title => after.Any(e => IsButton(e) && string.Equals(e.Name, title, StringComparison.OrdinalIgnoreCase)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(title => _raised.Add(title))
            .ToList();

        if (waiting.Count == 0)
            return null;

        var quoted = string.Join(", ", waiting.Take(4).Select(t => $"'{Short(t, 60)}'"));
        return $"NOT DONE YET: your actions brought a screen with {quoted}, which has not been pressed. " +
               "Press it only if the user's request requires it. If the request is already complete, stop without extra actions.";
    }

    private static (string Kind, string Name) KeyOf(ScreenElement e) =>
        (e.Kind.Trim().ToLowerInvariant(), e.Name.Trim().ToLowerInvariant());

    private static bool IsButton(ScreenElement e) =>
        ButtonKinds.Contains(e.Kind);

    internal static bool IsCommitButton(string name)
    {
        string normalized = NormalizeForWords(name);
        if (normalized.Length == 0) return false;

        string padded = $" {normalized} ";
        foreach (string phrase in NormalizedCommitPhrases)
        {
            if (padded.Contains($" {phrase} ", StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static string NormalizeForWords(string text)
    {
        var mapped = new StringBuilder(text.Length);
        foreach (char ch in text)
        {
            char folded = ch switch
            {
                'ı' or 'İ' or 'I' => 'i',
                'ğ' or 'Ğ' => 'g',
                'ş' or 'Ş' => 's',
                'ç' or 'Ç' => 'c',
                'ö' or 'Ö' => 'o',
                'ü' or 'Ü' => 'u',
                _ => char.ToLowerInvariant(ch)
            };
            mapped.Append(folded);
        }

        string decomposed = mapped.ToString().Normalize(NormalizationForm.FormD);
        var result = new StringBuilder(decomposed.Length);
        bool lastWasSpace = true;
        foreach (char ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
                continue;

            if (char.IsLetterOrDigit(ch))
            {
                result.Append(ch);
                lastWasSpace = false;
            }
            else if (!lastWasSpace)
            {
                result.Append(' ');
                lastWasSpace = true;
            }
        }

        return result.ToString().Trim();
    }

    private static string Short(string text, int maxLength)
    {
        string collapsed = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return collapsed.Length <= maxLength ? collapsed : collapsed[..maxLength];
    }
}
