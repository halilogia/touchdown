using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Touchdown.Errands;

/// <summary>
/// Deterministic guardrails for background web errands.
/// Decisions are enforced in code rather than by the model so untrusted page content cannot bypass them.
/// </summary>
public static class ErrandRules
{
    private static readonly string[] BlockedSuffixes = [".local", ".internal", ".localhost"];

    // Self-contained sensitive host list so this module compiles independently.
    // During integration this check may delegate to PrivacyShield.IsProtectedHost.
    private static readonly string[] SensitiveHosts =
    [
        // Password managers
        "1password.com", "bitwarden.com", "lastpass.com", "dashlane.com", "keepersecurity.com",
        "nordpass.com", "enpass.io", "roboform.com", "pass.proton.me",
        // Global payment and banking
        "paypal.com", "stripe.com", "wise.com", "revolut.com", "chase.com", "bankofamerica.com",
        "wellsfargo.com", "citibank.com", "citi.com", "hsbc.com", "barclays.co.uk",
        // Turkish banks and e-government
        "garantibbva.com.tr", "isbank.com.tr", "akbank.com", "yapikredi.com.tr", "ziraatbank.com.tr",
        "halkbank.com.tr", "vakifbank.com.tr", "qnbfinansbank.com", "qnb.com.tr", "denizbank.com",
        "teb.com.tr", "enpara.com", "papara.com", "turkiye.gov.tr"
    ];

    private static readonly string[] ApprovalPhrases =
    [
        // English single words
        "send", "buy", "purchase", "pay", "payment", "book", "booking", "reserve", "post", "publish",
        "delete", "remove", "erase", "submit", "checkout", "transfer", "unsubscribe", "donate",
        "subscribe", "order", "confirm", "approve", "tweet", "reply",
        // English phrases
        "sign up", "check out", "create account", "place order", "complete order", "complete purchase",
        "confirm order", "confirm booking", "confirm payment", "book now", "buy now", "order now",
        "pay now", "apply now", "start free trial", "delete account", "cancel subscription",
        "send money", "wire transfer",
        // Turkish single words (normalized ASCII)
        "gonder", "satin", "ode", "odeme", "rezervasyon", "rezerve", "yayinla", "paylas",
        "sil", "kaldir", "onayla", "aktar", "havale", "eft", "siparis", "bagis", "yanitla",
        // Turkish phrases (normalized ASCII)
        "satin al", "odeme yap", "siparis ver", "siparisi tamamla", "siparisi onayla",
        "rezervasyon yap", "hesap olustur", "uye ol", "kayit ol", "abonelikten cik",
        "aboneligi iptal", "hesabi sil", "para gonder", "para transferi", "transfer et",
        "gonderi paylas", "formu gonder", "basvuruyu gonder"
    ];

    private static readonly string[] SecretFieldPhrases =
    [
        "password", "passwd", "passcode", "sifre", "parola", "cvv", "cvc", "otp",
        "pin code", "security code", "guvenlik kodu", "one time code", "dogrulama kodu",
        "cc csc", "current password", "new password", "kredi karti", "card number",
        "kart numarasi", "iban"
    ];

    /// <summary>
    /// Returns a localized refusal reason if a background errand must not open <paramref name="uri"/>, or null if allowed.
    /// Blocks null, non-http(s), localhost/loopback, RFC1918 private IPs, link-local, local domains, IPv4-mapped private IPv6,
    /// and sensitive banking or password-manager hosts.
    /// </summary>
    public static string? RefuseUrl(Uri? uri)
    {
        if (uri is null || !uri.IsAbsoluteUri)
            return T("Geçerli bir adres verilmedi.", "No valid URL was provided.");

        if (!uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return T("Yalnızca http ve https adresleri açılabilir.", "Only http and https URLs are allowed.");

        if (!string.IsNullOrEmpty(uri.UserInfo))
            return T("Kimlik bilgisi içeren adresler açılmaz.", "URLs containing embedded credentials are blocked.");

        string rawHost = ExtractRawHost(uri.OriginalString);
        if (rawHost.Length > 0 && IsBlockedHost(rawHost))
            return T($"{rawHost} güvenli bir genel web adresi değil.", $"{rawHost} is not allowed for background tasks.");

        string canonicalHost = uri.Host.Trim().Trim('[', ']').TrimEnd('.').ToLowerInvariant();
        if (canonicalHost.Length == 0)
            return T("Geçerli bir alan adı bulunamadı.", "No valid host was found.");

        if (PrivacyShield.IsProtectedHost(canonicalHost) || IsBlockedHost(canonicalHost))
            return T($"{canonicalHost} arka plan görevleri için engellendi.", $"{canonicalHost} is blocked for background tasks.");

        return null;
    }

    /// <summary>
    /// Returns true if the requested action requires explicit user approval before running.
    /// Checks normalized Turkish and English action words with word boundaries as well as secret/password fields.
    /// </summary>
    public static bool NeedsApproval(string op, string? label, string? text)
    {
        string normalizedOp = (op ?? string.Empty).Trim().ToLowerInvariant();
        if (normalizedOp is "navigate" or "scroll" or "done" or "blocked")
            return false;

        string normalizedLabel = Normalize(label);
        if (normalizedLabel.Length > 0 && HasAnyPhrase(normalizedLabel, SecretFieldPhrases))
            return true;

        if (normalizedOp == "type")
            return false;

        if (normalizedLabel.Length > 0 && HasAnyPhrase(normalizedLabel, ApprovalPhrases))
            return true;

        if (normalizedOp == "select")
        {
            string normalizedText = Normalize(text);
            if (normalizedText.Length > 0 && HasAnyPhrase(normalizedText, SecretFieldPhrases))
                return true;
        }

        return false;
    }

    private static bool IsBlockedHost(string raw)
    {
        string host = raw.Trim().Trim('[', ']').TrimEnd('.').ToLowerInvariant();
        if (host.Length == 0)
            return true;

        if (host == "localhost")
            return true;

        foreach (string suffix in BlockedSuffixes)
        {
            if (host.EndsWith(suffix, StringComparison.Ordinal))
                return true;
        }

        if (TryParseNonStandardIPv4(host, out uint numericIp))
            return IsBlockedIPv4(new IPAddress(BitConverter.GetBytes(IPAddress.HostToNetworkOrder((int)numericIp))));

        if (IPAddress.TryParse(host, out IPAddress? ip))
            return IsBlockedIp(ip);

        foreach (string sensitive in SensitiveHosts)
        {
            if (host == sensitive || host.EndsWith("." + sensitive, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    private static bool IsBlockedIp(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6)
            return IsBlockedIPv4(ip.MapToIPv4());

        if (ip.AddressFamily == AddressFamily.InterNetwork)
            return IsBlockedIPv4(ip);

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.IPv6None) || ip.Equals(IPAddress.IPv6Any))
                return true;

            byte[] bytes = ip.GetAddressBytes();
            // Link-local fe80::/10
            if (bytes[0] == 0xFE && (bytes[1] & 0xC0) == 0x80)
                return true;
            // Unique local fc00::/7
            if ((bytes[0] & 0xFE) == 0xFC)
                return true;

            return false;
        }

        return true;
    }

    private static bool IsBlockedIPv4(IPAddress ip)
    {
        byte[] b = ip.GetAddressBytes();
        if (b.Length != 4)
            return true;

        // 0.0.0.0/8 (unspecified / this network)
        if (b[0] == 0) return true;
        // 127.0.0.0/8 (loopback)
        if (b[0] == 127) return true;
        // 10.0.0.0/8 (RFC1918)
        if (b[0] == 10) return true;
        // 172.16.0.0/12 (RFC1918)
        if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;
        // 192.168.0.0/16 (RFC1918)
        if (b[0] == 192 && b[1] == 168) return true;
        // 169.254.0.0/16 (link-local / cloud metadata)
        if (b[0] == 169 && b[1] == 254) return true;
        // 255.255.255.255 (broadcast)
        if (b[0] == 255 && b[1] == 255 && b[2] == 255 && b[3] == 255) return true;

        return false;
    }

    private static string ExtractRawHost(string original)
    {
        int schemeEnd = original.IndexOf("://", StringComparison.Ordinal);
        if (schemeEnd < 0)
            return string.Empty;

        int start = schemeEnd + 3;
        int end = original.Length;
        for (int i = start; i < original.Length; i++)
        {
            char c = original[i];
            if (c is '/' or '?' or '#')
            {
                end = i;
                break;
            }
        }

        string authority = original[start..end];
        int at = authority.LastIndexOf('@');
        if (at >= 0)
            authority = authority[(at + 1)..];

        if (authority.StartsWith('['))
        {
            int close = authority.IndexOf(']');
            return close > 0 ? authority[1..close] : authority;
        }

        int colon = authority.LastIndexOf(':');
        return colon > 0 ? authority[..colon] : authority;
    }

    /// <summary>Catches integer, hex, and octal IPv4 encodings such as 2130706433 or 0x7f000001.</summary>
    private static bool TryParseNonStandardIPv4(string host, out uint address)
    {
        address = 0;
        string[] parts = host.Split('.');
        if (parts.Length is < 1 or > 4)
            return false;

        Span<ulong> values = stackalloc ulong[4];
        for (int i = 0; i < parts.Length; i++)
        {
            if (!TryParseIPv4Part(parts[i], out values[i]))
                return false;
        }

        if (parts.Length == 1)
        {
            if (values[0] > uint.MaxValue) return false;
            address = (uint)values[0];
            return true;
        }

        for (int i = 0; i < parts.Length - 1; i++)
        {
            if (values[i] > 255) return false;
        }

        int remainingBits = (5 - parts.Length) * 8;
        ulong maxLast = (1UL << remainingBits) - 1;
        if (values[parts.Length - 1] > maxLast)
            return false;

        ulong result = values[parts.Length - 1];
        for (int i = 0; i < parts.Length - 1; i++)
            result |= values[i] << ((3 - i) * 8);

        address = (uint)result;
        return true;
    }

    private static bool TryParseIPv4Part(string part, out ulong value)
    {
        value = 0;
        if (part.Length == 0)
            return false;

        if (part.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            string hex = part[2..];
            return hex.Length > 0 && ulong.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
        }

        if (part.Length > 1 && part[0] == '0')
        {
            foreach (char c in part)
            {
                if (c < '0' || c > '7')
                    return false;
                value = value * 8 + (ulong)(c - '0');
                if (value > uint.MaxValue)
                    return false;
            }
            return true;
        }

        return ulong.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    private static bool HasAnyPhrase(string normalized, string[] phrases)
    {
        string padded = $" {normalized} ";
        foreach (string phrase in phrases)
        {
            if (padded.Contains($" {phrase} ", StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static string Normalize(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return string.Empty;

        string folded = input
            .Replace('ı', 'i')
            .Replace('İ', 'i')
            .Replace('ğ', 'g').Replace('Ğ', 'g')
            .Replace('ü', 'u').Replace('Ü', 'u')
            .Replace('ş', 's').Replace('Ş', 's')
            .Replace('ö', 'o').Replace('Ö', 'o')
            .Replace('ç', 'c').Replace('Ç', 'c')
            .ToLowerInvariant()
            .Normalize(NormalizationForm.FormD);

        var builder = new StringBuilder(folded.Length);
        bool prevSpace = true;
        foreach (char c in folded)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
                continue;

            if (char.IsLetterOrDigit(c))
            {
                builder.Append(c);
                prevSpace = false;
            }
            else if (!prevSpace)
            {
                builder.Append(' ');
                prevSpace = true;
            }
        }

        return builder.ToString().Trim();
    }
}
