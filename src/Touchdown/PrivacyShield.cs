using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Text;

namespace Touchdown;

/// <summary>
/// Identifies password managers, sensitive banking/wallet/vault windows and hosts,
/// and masks protected pixels locally before screenshots leave the device.
/// </summary>
public static class PrivacyShield
{
    private static readonly ImageCodecInfo JpegCodec =
        ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);

    private static readonly Color MaskColor = Color.FromArgb(255, 18, 18, 24);
    private static readonly Color BorderColor = Color.FromArgb(255, 58, 62, 76);
    private static readonly Color HeadingColor = Color.FromArgb(255, 232, 236, 244);
    private static readonly Color BodyColor = Color.FromArgb(255, 168, 176, 192);

    /// <summary>Lowercase process names of password managers, authenticators, crypto wallets, and Windows security prompts.</summary>
    private static readonly string[] ProtectedProcesses =
    [
        // Password managers
        "1password", "1password7", "1password8", "onepassword", "com.1password",
        "bitwarden", "com.bitwarden", "com.bitwarden.desktop",
        "keepass", "keepass2", "keepassxc", "org.keepassxc",
        "dashlane", "com.dashlane",
        "nordpass", "com.nordpass",
        "protonpass", "proton pass", "me.proton.pass", "ch.protonmail.pass",
        "lastpass", "com.lastpass",
        "enpass", "in.sinew.enpass",
        "roboform", "com.siber.roboform",
        "keeper", "keeperpasswordmanager", "keeper password manager", "com.callpod.keeper",
        "icloudpasswords", "icloud passwords",
        "pwsafe", "passwordsafe", "strongbox", "macpass", "secrets",
        // Authenticators, private mail & messengers
        "authy", "ente_auth", "ente auth", "yubico authenticator",
        "protonmail", "proton mail", "tutanota", "tuta", "signal",
        // Hardware & software crypto wallets
        "ledger live", "ledger-live", "trezor suite", "trezor-suite",
        "exodus", "phantom", "electrum", "bitcoin core", "bitcoin-qt",
        "sparrow wallet", "wasabi wallet", "wassabee", "atomic wallet", "monero-wallet-gui", "nault",
        // Windows security prompts
        "consent", "credentialuibroker", "lockapp", "logonui", "winlogon",
        "sechealthui", "smartscreen", "securityhealthsystray"
    ];

    /// <summary>Lowercase hostnames matching exact host or subdomain boundary (from Benson privacy-apps.json + TR banks/wallets).</summary>
    private static readonly string[] ProtectedHosts =
    [
        // Password manager web vaults
        "1password.com", "1password.ca", "1password.eu",
        "bitwarden.com", "bitwarden.eu",
        "lastpass.com", "dashlane.com",
        "keepersecurity.com", "keepersecurity.eu",
        "nordpass.com", "pass.proton.me", "roboform.com",
        "passwords.google.com", "vault.zoho.com",
        // Turkish banks, wallets & exchanges
        "garantibbva.com.tr", "garanti.com.tr",
        "isbank.com.tr", "isbankasi.com.tr",
        "ziraatbank.com.tr", "ziraatkatilim.com.tr",
        "akbank.com", "akbank.com.tr",
        "yapikredi.com.tr",
        "qnb.com.tr", "qnbfinansbank.com", "finansbank.com.tr",
        "vakifbank.com.tr", "vakifkatilim.com.tr",
        "halkbank.com.tr",
        "denizbank.com", "denizbank.com.tr",
        "enpara.com", "enpara.com.tr",
        "papara.com",
        "teb.com.tr", "kuveytturk.com.tr", "albaraka.com.tr", "turkiyefinans.com.tr",
        "emlakkatilim.com.tr", "fibabanka.com.tr", "odeabank.com.tr", "sekerbank.com.tr",
        "anadolubank.com.tr", "ing.com.tr", "hsbc.com.tr", "alternatifbank.com.tr",
        "burgan.com.tr", "on.com.tr", "hayatfinans.com.tr", "tom.com.tr", "nkolay.com",
        "paribu.com", "btcturk.com", "binance.tr",
        "ininal.com", "tosla.com", "paycell.com.tr", "sipay.com.tr", "moka.com", "iyzico.com", "param.com.tr",
        // International banks, cards & payments
        "chase.com", "bankofamerica.com", "wellsfargo.com", "citi.com", "citibank.com",
        "capitalone.com", "usbank.com", "pnc.com", "schwab.com", "fidelity.com", "vanguard.com",
        "americanexpress.com", "discover.com", "ally.com", "sofi.com", "chime.com", "usaa.com",
        "navyfederal.org", "truist.com", "tdbank.com", "citizensbank.com", "regions.com", "key.com",
        "53.com", "huntington.com", "synchrony.com", "mysynchrony.com", "marcus.com", "etrade.com",
        "robinhood.com", "merrilledge.com", "ml.com", "betterment.com", "wealthfront.com",
        "paypal.com", "venmo.com", "cash.app", "wise.com", "revolut.com", "monzo.com",
        "barclays.com", "barclays.co.uk", "hsbc.com", "hsbc.co.uk",
        "lloydsbank.com", "lloydsbank.co.uk", "natwest.com", "santander.co.uk", "nationwide.co.uk",
        "halifax.co.uk", "halifax-online.co.uk", "tsb.co.uk", "starlingbank.com", "firstdirect.com",
        "virginmoney.com", "rbs.co.uk", "bankofscotland.co.uk",
        "n26.com", "bunq.com", "deutsche-bank.de", "commerzbank.de", "sparkasse.de",
        "ing.nl", "ing.de", "abnamro.nl", "rabobank.nl",
        "rbcroyalbank.com", "td.com", "scotiabank.com", "bmo.com", "cibc.com", "tangerine.ca", "desjardins.com",
        "commbank.com.au", "westpac.com.au", "anz.com", "anz.com.au", "nab.com.au",
        "onlinesbi.sbi", "hdfcbank.com", "icicibank.com", "axisbank.com",
        "mufg.jp", "smbc.co.jp", "mizuhobank.co.jp", "jp-bank.japanpost.jp",
        "emiratesnbd.com", "alrajhibank.com.sa",
        // Crypto exchanges
        "coinbase.com", "kraken.com", "binance.com", "gemini.com", "crypto.com"
    ];

    /// <summary>Normalized (ASCII lowercase, diacritics folded) keywords checked on word boundaries in window titles.</summary>
    private static readonly string[] ProtectedTitleKeywords =
    [
        // Password vaults
        "1password", "bitwarden", "bitwarden vault", "keepass", "keepassxc",
        "dashlane", "nordpass", "protonpass", "proton pass", "lastpass",
        "enpass", "roboform", "keeper password manager",
        // Turkish banks & wallets
        "garantibbva", "garanti bbva", "isbank", "isbankasi", "is bankasi",
        "ziraatbank", "ziraat bankasi", "ziraat bank", "ziraat katilim",
        "akbank", "yapikredi", "yapi kredi", "qnb", "qnbfinansbank", "finansbank",
        "vakifbank", "vakifkatilim", "vakif katilim", "halkbank", "denizbank",
        "enpara", "papara", "kuveytturk", "kuveyt turk", "turkiye finans",
        "fibabanka", "odeabank", "sekerbank", "anadolubank", "paribu", "btcturk",
        // International banks, wallets & crypto
        "binance", "coinbase", "kraken", "paypal", "wise", "revolut", "monzo", "n26",
        "chase", "bank of america", "bankofamerica", "wells fargo", "wellsfargo",
        "citibank", "hsbc", "barclays", "american express", "capital one",
        "deutsche bank", "commerzbank", "sparkasse", "rabobank",
        "lloyds bank", "natwest", "santander", "ledger live", "trezor suite"
    ];

    public static bool IsProtectedWindow(string? processName, string? windowTitle)
    {
        if (IsProtectedProcess(processName)) return true;
        if (string.IsNullOrWhiteSpace(windowTitle)) return false;

        var normalized = FoldTurkishAscii(windowTitle);
        foreach (var keyword in ProtectedTitleKeywords)
        {
            if (ContainsWholePhrase(normalized, keyword)) return true;
        }

        // Also catch literal protected hostnames appearing in titles (e.g. "login.paypal.com").
        foreach (var host in ProtectedHosts)
        {
            if (ContainsHostToken(normalized, host)) return true;
        }

        return false;
    }

    public static bool IsProtectedHost(string? host)
    {
        if (NormalizeHost(host) is not { } normalized) return false;
        foreach (var protectedHost in ProtectedHosts)
        {
            if (normalized == protectedHost || normalized.EndsWith("." + protectedHost, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    /// <summary>Draws solid dark opaque redaction rectangles over password fields before JPEG encoding.</summary>
    public static void MaskRectangles(Bitmap bitmap, IReadOnlyList<Rectangle> rects, Point captureOrigin)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        if (rects is null || rects.Count == 0) return;

        var bounds = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
        using var graphics = Graphics.FromImage(bitmap);
        using var brush = new SolidBrush(MaskColor);

        foreach (var rect in rects)
        {
            var local = new Rectangle(rect.X - captureOrigin.X, rect.Y - captureOrigin.Y, rect.Width, rect.Height);
            local.Intersect(bounds);
            if (local.Width > 0 && local.Height > 0)
                graphics.FillRectangle(brush, local);
        }
    }

    /// <summary>Creates a lightweight dark placeholder JPEG so zero pixels from a protected window reach the API.</summary>
    public static byte[] CreateRedactedPlaceholderJpeg(int width, int height, string? label = null)
    {
        int safeWidth = Math.Max(64, width);
        int safeHeight = Math.Max(64, height);

        using var bitmap = new Bitmap(safeWidth, safeHeight, PixelFormat.Format24bppRgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.Clear(MaskColor);

            int padX = Math.Min(safeWidth / 6, 48);
            int padY = Math.Min(safeHeight / 6, 48);
            var frame = new Rectangle(padX, padY, Math.Max(1, safeWidth - padX * 2), Math.Max(1, safeHeight - padY * 2));
            using var pen = new Pen(BorderColor, 2f);
            graphics.DrawRectangle(pen, frame);

            var heading = T("Gizli Pencere Koruması", "Protected Window");
            var body = string.IsNullOrWhiteSpace(label)
                ? T("Bu pencere gizlilik koruması nedeniyle gizlendi.", "This window is hidden by privacy protection.")
                : label;

            float headingSize = Math.Clamp(safeWidth / 38f, 11f, 28f);
            float bodySize = Math.Clamp(safeWidth / 58f, 9f, 16f);

            using var headingFont = new Font("Segoe UI", headingSize, FontStyle.Bold, GraphicsUnit.Pixel);
            using var bodyFont = new Font("Segoe UI", bodySize, FontStyle.Regular, GraphicsUnit.Pixel);
            using var headingBrush = new SolidBrush(HeadingColor);
            using var bodyBrush = new SolidBrush(BodyColor);
            using var format = new StringFormat
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center,
                Trimming = StringTrimming.EllipsisWord
            };

            var headingArea = new RectangleF(frame.X + 12, frame.Y + frame.Height * 0.30f, Math.Max(1, frame.Width - 24), frame.Height * 0.22f);
            var bodyArea = new RectangleF(frame.X + 12, frame.Y + frame.Height * 0.52f, Math.Max(1, frame.Width - 24), frame.Height * 0.28f);
            graphics.DrawString(heading, headingFont, headingBrush, headingArea, format);
            graphics.DrawString(body, bodyFont, bodyBrush, bodyArea, format);
        }

        using var ms = new MemoryStream();
        using var parameters = new EncoderParameters(1);
        parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 80L);
        bitmap.Save(ms, JpegCodec, parameters);
        return ms.ToArray();
    }

    private static bool IsProtectedProcess(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName)) return false;
        var name = processName.Trim().ToLowerInvariant();
        if (name.EndsWith(".exe", StringComparison.Ordinal))
            name = name[..^4];
        if (name.Length == 0) return false;

        foreach (var entry in ProtectedProcesses)
        {
            if (name == entry) return true;
            if (name.Length > entry.Length && name.StartsWith(entry, StringComparison.Ordinal))
            {
                char next = name[entry.Length];
                if (next is '.' or '-' or ' ' or '_') return true;
            }
        }

        return false;
    }

    private static string? NormalizeHost(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var trimmed = raw.Trim();

        if (trimmed.Contains("://", StringComparison.Ordinal))
        {
            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ||
                uri.Scheme is not ("http" or "https") ||
                string.IsNullOrEmpty(uri.Host))
                return null;
            trimmed = uri.Host;
        }

        var host = trimmed.ToLowerInvariant();
        while (host.EndsWith('.')) host = host[..^1];
        if (host.StartsWith("*.", StringComparison.Ordinal)) host = host[2..];
        while (host.StartsWith('.')) host = host[1..];
        if (host.StartsWith("www.", StringComparison.Ordinal) && host[4..].Contains('.'))
            host = host[4..];

        if (host.Length == 0 || host.Length > 253 || !host.Contains('.')) return null;
        foreach (char c in host)
        {
            if (!(c is >= 'a' and <= 'z' || c is >= '0' and <= '9' || c is '.' or '-'))
                return null;
        }

        var labels = host.Split('.');
        if (labels.Length < 2) return null;
        foreach (var label in labels)
        {
            if (label.Length == 0 || label.Length > 63 || label.StartsWith('-') || label.EndsWith('-'))
                return null;
        }

        return host;
    }

    private static string FoldTurkishAscii(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (char raw in text)
        {
            char c = raw switch
            {
                'ı' or 'İ' or 'I' => 'i',
                'ğ' or 'Ğ' => 'g',
                'ü' or 'Ü' => 'u',
                'ş' or 'Ş' => 's',
                'ö' or 'Ö' => 'o',
                'ç' or 'Ç' => 'c',
                _ => char.ToLowerInvariant(raw)
            };

            foreach (char d in c.ToString().Normalize(NormalizationForm.FormD))
            {
                if (CharUnicodeInfo.GetUnicodeCategory(d) != UnicodeCategory.NonSpacingMark)
                    sb.Append(d);
            }
        }
        return sb.ToString();
    }

    private static bool ContainsWholePhrase(string text, string phrase)
    {
        int index = 0;
        while ((index = text.IndexOf(phrase, index, StringComparison.Ordinal)) >= 0)
        {
            bool leftOk = index == 0 || !char.IsLetterOrDigit(text[index - 1]);
            int end = index + phrase.Length;
            bool rightOk = end == text.Length || !char.IsLetterOrDigit(text[end]);
            if (leftOk && rightOk) return true;
            index++;
        }
        return false;
    }

    private static bool ContainsHostToken(string text, string host)
    {
        int index = 0;
        while ((index = text.IndexOf(host, index, StringComparison.Ordinal)) >= 0)
        {
            // Accept exact start or subdomain separator '.' before the host, never e.g. "notpaypal.com".
            bool leftOk = index == 0 || !char.IsLetterOrDigit(text[index - 1]) && text[index - 1] != '-';
            int end = index + host.Length;
            bool rightOk = end == text.Length || !char.IsLetterOrDigit(text[end]) && text[end] is not ('-' or '.');
            if (leftOk && rightOk) return true;
            index++;
        }
        return false;
    }
}
