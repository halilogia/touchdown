using System.Text;
using System.Text.RegularExpressions;

namespace Touchdown;

/// <summary>
/// Local on-device redactor that scrubs API keys, tokens, private keys, credentialed URLs,
/// JWTs, US SSNs, and Luhn-valid payment card numbers before any text leaves the machine.
/// </summary>
public static class PrivacyRedactor
{
    public const string Replacement = "[REDACTED]";

    private readonly record struct SecretScanHint(bool MayHavePattern, bool MayHaveCard);

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

    private static readonly Regex FusedSecretRegex = new(
        string.Join("|",
        [
            @"(?s:-----BEGIN [A-Z0-9 ]*PRIVATE KEY(?: BLOCK)?-----.*?(?:-----END [A-Z0-9 ]*PRIVATE KEY(?: BLOCK)?-----|$))",
            @"(?i:postgres|postgresql|mysql|mongodb(?:\+srv)?|redis|rediss|amqp|amqps|https?|ftps?|sftp|ssh|wss?)://[^:\s/@]+:[^@\s/]+@",
            // Guard against matching words ending in "sk-", such as "task-management-overview".
            @"(?<![A-Za-z0-9])sk-(?:ant-|proj-|live-|test-|or-v1-)[A-Za-z0-9_\-]{16,}",
            @"(?<![A-Za-z0-9])sk-[A-Za-z0-9_\-]{16,}",
            @"(?:sk|rk)_(?:live|test)_[A-Za-z0-9]{16,}",
            @"whsec_[A-Za-z0-9]{16,}",
            @"gh[pousr]_[A-Za-z0-9]{20,}",
            @"github_pat_[A-Za-z0-9_]{22,}",
            @"glpat-[A-Za-z0-9_\-]{20,}",
            @"hf_[A-Za-z0-9]{20,}",
            @"npm_[A-Za-z0-9]{20,}",
            @"pypi-[A-Za-z0-9_\-]{20,}",
            @"AIza[0-9A-Za-z\-_]{25,}",
            @"vck_[A-Za-z0-9_\-]{20,}",
            @"AWS_SECRET_ACCESS_KEY\s*[:=]\s*['""]?[A-Za-z0-9/+=]{32,}['""]?",
            @"(?:AKIA|ASIA)[0-9A-Z]{16}",
            @"xox[baprs]-[0-9A-Za-z\-]{12,}",
            @"gsk_[A-Za-z0-9]{20,}",
            @"xai-[A-Za-z0-9_\-]{20,}",
            @"(?i:bearer|basic)\s+[A-Za-z0-9\-_\.\+/=]{16,}",
            @"eyJ[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{10,}",
            @"\b[0-9]{3}-[0-9]{2}-[0-9]{4}\b"
        ]),
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    public static bool ContainsSecret(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        var hint = ScanSecretHint(text);
        if (!hint.MayHavePattern && !hint.MayHaveCard) return false;
        try
        {
            if (hint.MayHavePattern && FusedSecretRegex.IsMatch(text)) return true;
            return hint.MayHaveCard && CardNumbers(text).Count > 0;
        }
        catch (RegexMatchTimeoutException)
        {
            return true;
        }
    }

    public static string Redact(string text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var hint = ScanSecretHint(text);
        if (!hint.MayHavePattern && !hint.MayHaveCard) return text;

        var output = text;
        try
        {
            if (hint.MayHavePattern)
                output = FusedSecretRegex.Replace(output, Replacement);

            if (hint.MayHaveCard && CardNumbers(output) is { Count: > 0 } cards)
            {
                var builder = new StringBuilder(output.Length);
                int from = 0;
                foreach (var (start, end) in cards)
                {
                    builder.Append(output, from, start - from).Append(Replacement);
                    from = end;
                }
                output = builder.Append(output, from, output.Length - from).ToString();
            }

            return output;
        }
        catch (RegexMatchTimeoutException)
        {
            return Replacement;
        }
    }

    /// <summary>Returns a redacted copy only when at least one element name contains a secret.</summary>
    public static IReadOnlyList<ScreenElement> RedactElements(IReadOnlyList<ScreenElement> elements)
    {
        if (elements.Count == 0) return elements;

        List<ScreenElement>? copy = null;
        for (int i = 0; i < elements.Count; i++)
        {
            var element = elements[i];
            var redacted = Redact(element.Name);
            if (!ReferenceEquals(redacted, element.Name) && !string.Equals(redacted, element.Name, StringComparison.Ordinal))
            {
                copy ??= new List<ScreenElement>(elements.Count);
                if (copy.Count == 0)
                {
                    for (int j = 0; j < i; j++) copy.Add(elements[j]);
                }
                copy.Add(element with { Name = redacted });
            }
            else if (copy is not null)
            {
                copy.Add(element);
            }
        }

        return copy ?? elements;
    }

    private static SecretScanHint ScanSecretHint(string text)
    {
        if (text.Length < 11) return default;

        var s = text.AsSpan();
        int len = s.Length;
        int digitCount = 0;
        bool hasDash = false;
        bool hasScheme = false;
        bool hasAt = false;
        bool mayHavePattern = false;

        for (int i = 0; i < len; i++)
        {
            char c = s[i];
            if (c is >= '0' and <= '9')
            {
                digitCount++;
            }
            else if (c == '-')
            {
                hasDash = true;
                if (!mayHavePattern && MatchesAscii(s, i, "-----BEGIN "))
                    mayHavePattern = true;
            }
            else if (c == '@')
            {
                hasAt = true;
            }
            else if (c == ':')
            {
                if (!hasScheme && MatchesAscii(s, i, "://"))
                    hasScheme = true;
            }
            else if (!mayHavePattern)
            {
                switch (c)
                {
                    case 's':
                        if (MatchesAscii(s, i, "sk-") || MatchesAscii(s, i, "sk_live_") || MatchesAscii(s, i, "sk_test_"))
                            mayHavePattern = true;
                        break;
                    case 'r':
                        if (MatchesAscii(s, i, "rk_live_") || MatchesAscii(s, i, "rk_test_"))
                            mayHavePattern = true;
                        break;
                    case 'w':
                        if (MatchesAscii(s, i, "whsec_"))
                            mayHavePattern = true;
                        break;
                    case 'g':
                        if (i + 3 < len && s[i + 1] == 'h' && s[i + 3] == '_' && s[i + 2] is 'p' or 'o' or 'u' or 's' or 'r')
                            mayHavePattern = true;
                        else if (MatchesAscii(s, i, "github_pat_") || MatchesAscii(s, i, "glpat-") || MatchesAscii(s, i, "gsk_"))
                            mayHavePattern = true;
                        break;
                    case 'h':
                        if (MatchesAscii(s, i, "hf_")) mayHavePattern = true;
                        break;
                    case 'n':
                        if (MatchesAscii(s, i, "npm_")) mayHavePattern = true;
                        break;
                    case 'p':
                        if (MatchesAscii(s, i, "pypi-")) mayHavePattern = true;
                        break;
                    case 'A':
                        if (MatchesAscii(s, i, "AIza") || MatchesAscii(s, i, "AKIA") || MatchesAscii(s, i, "ASIA") ||
                            MatchesAscii(s, i, "AWS_SECRET_ACCESS_KEY"))
                            mayHavePattern = true;
                        break;
                    case 'v':
                        if (MatchesAscii(s, i, "vck_")) mayHavePattern = true;
                        break;
                    case 'x':
                        if (MatchesAscii(s, i, "xai-"))
                            mayHavePattern = true;
                        else if (i + 4 < len && s[i + 1] == 'o' && s[i + 2] == 'x' && s[i + 4] == '-' && s[i + 3] is 'b' or 'a' or 'p' or 'r' or 's')
                            mayHavePattern = true;
                        break;
                    case 'B':
                    case 'b':
                        if ((MatchesAsciiIgnoreCase(s, i, "bearer") && i + 6 < len && char.IsWhiteSpace(s[i + 6])) ||
                            (MatchesAsciiIgnoreCase(s, i, "basic") && i + 5 < len && char.IsWhiteSpace(s[i + 5])))
                            mayHavePattern = true;
                        break;
                    case 'e':
                        if (MatchesAscii(s, i, "eyJ")) mayHavePattern = true;
                        break;
                }
            }

            if (mayHavePattern && digitCount >= 13)
                return new SecretScanHint(true, true);
        }

        if ((hasScheme && hasAt) || (digitCount >= 9 && hasDash))
            mayHavePattern = true;

        return new SecretScanHint(mayHavePattern, digitCount >= 13);
    }

    private static bool MatchesAscii(ReadOnlySpan<char> s, int offset, string lit)
    {
        if (offset + lit.Length > s.Length) return false;
        for (int j = 0; j < lit.Length; j++)
        {
            if (s[offset + j] != lit[j]) return false;
        }
        return true;
    }

    private static bool MatchesAsciiIgnoreCase(ReadOnlySpan<char> s, int offset, string lowerLit)
    {
        if (offset + lowerLit.Length > s.Length) return false;
        for (int j = 0; j < lowerLit.Length; j++)
        {
            char c = s[offset + j];
            if (c is >= 'A' and <= 'Z') c = (char)(c | 0x20);
            if (c != lowerLit[j]) return false;
        }
        return true;
    }

    /// <summary>
    /// Finds payment card candidates: 13 to 19 ASCII digits (in one piece or separated by spaces/hyphens)
    /// that pass the Luhn check. Skips decimals, embedded identifier fragments, and prefixes that cards do not use.
    /// </summary>
    private static List<(int Start, int End)> CardNumbers(string text)
    {
        var found = new List<(int Start, int End)>();
        var groups = new List<(int Start, int End)>();

        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] is < '0' or > '9') continue;
            int first = i;
            groups.Clear();

            while (true)
            {
                int start = i;
                while (i < text.Length && text[i] is >= '0' and <= '9') i++;
                groups.Add((start, i));
                if (i + 1 >= text.Length || text[i] is not (' ' or '-' or '\u00A0' or '\u202F') || text[i + 1] is < '0' or > '9')
                    break;
                i++;
            }

            if (i - first < 13) continue;

            for (int a = 0; a < groups.Count;)
            {
                int last = LastOfCard(text, groups, a);
                if (last >= 0) found.Add((groups[a].Start, groups[last].End));
                a = last >= 0 ? last + 1 : a + 1;
            }
        }

        return found;
    }

    private static int LastOfCard(string text, List<(int Start, int End)> groups, int a)
    {
        int Length(int g) => groups[g].End - groups[g].Start;
        bool IsPartOfWord(int at) => at >= 0 && at < text.Length && (char.IsLetter(text[at]) || text[at] == '_');

        int start = groups[a].Start;
        if (IsPartOfWord(start - 1) || text[start] is '0' or '1' || text.AsSpan(start) is ['2', '0' or '1', ..])
            return -1;

        int digits = 0;
        int end = -1;
        bool isEven = true;
        bool isLong = true;

        for (int b = a; b < groups.Count && digits + Length(b) <= 19; b++)
        {
            digits += Length(b);
            isEven &= Length(b) == Length(a);
            isLong &= b == a || Length(b - 1) >= 3;
            bool isDecimal = b == a && start >= 2 && text[start - 1] == '.' && text[start - 2] is >= '0' and <= '9';
            if (digits >= 13 && (isEven || isLong) && !isDecimal && !IsPartOfWord(groups[b].End) &&
                PassesLuhn(text.AsSpan(start, groups[b].End - start)))
            {
                end = b;
            }
        }

        return end;
    }

    internal static bool PassesLuhn(ReadOnlySpan<char> raw)
    {
        Span<int> digits = stackalloc int[19];
        int count = 0;
        int distinctMask = 0;
        int distinctCount = 0;

        foreach (char c in raw)
        {
            if (c is < '0' or > '9') continue;
            if (count >= 19) return false;
            int d = c - '0';
            digits[count++] = d;
            int bit = 1 << d;
            if ((distinctMask & bit) == 0)
            {
                distinctMask |= bit;
                distinctCount++;
            }
        }

        if (count is < 13 or > 19 || distinctCount <= 1) return false;

        int sum = 0;
        for (int i = count - 1, rev = 0; i >= 0; i--, rev++)
        {
            int d = digits[i];
            if ((rev & 1) == 1)
            {
                d *= 2;
                if (d > 9) d -= 9;
            }
            sum += d;
        }

        return sum % 10 == 0;
    }
}
