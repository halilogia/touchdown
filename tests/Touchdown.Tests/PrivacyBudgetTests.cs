using System.Drawing;
using System.Drawing.Imaging;
using System.Text.Json;
using NUnit.Framework;

namespace Touchdown.Tests;

public class PrivacyBudgetTests
{
    private string _tempDir = "";
    private string _originalLanguage = Texts.English;

    [SetUp]
    public void SetUp()
    {
        _originalLanguage = Texts.Language;
        _tempDir = Path.Combine(Path.GetTempPath(), "touchdown-privacy-budget-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [TearDown]
    public void TearDown()
    {
        Texts.Language = _originalLanguage;
        try
        {
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true);
        }
        catch (IOException) { }
    }

    // ---- PrivacyRedactor ----

    [Test]
    public void Redactor_MasksAllSupportedSecretPatterns()
    {
        var pem = "-----BEGIN RSA PRIVATE KEY-----\nMIIEpAIBAAKCAQEAfake\n-----END RSA PRIVATE KEY-----";
        var cases = new[]
        {
            pem,
            "-----BEGIN PRIVATE KEY-----\ntruncatedWithoutEnd",
            "https://alice:hunter2@example.com/private",
            "postgres://admin:supersecret@db.internal:5432/app",
            "mongodb+srv://user:pass@cluster.example.net/db",
            "redis://default:token123@cache.local:6379",
            "sk-" + new string('A', 24),
            "sk-ant-" + new string('B', 24),
            "sk-proj-" + new string('C', 24),
            "sk-or-v1-" + new string('D', 24),
            "sk_live_" + new string('E', 24),
            "rk_live_" + new string('F', 24),
            "whsec_" + new string('G', 24),
            "ghp_" + new string('a', 24),
            "gho_" + new string('b', 24),
            "ghu_" + new string('c', 24),
            "ghs_" + new string('d', 24),
            "ghr_" + new string('e', 24),
            "github_pat_" + new string('f', 26),
            "glpat-" + new string('g', 24),
            "hf_" + new string('h', 24),
            "npm_" + new string('i', 24),
            "pypi-" + new string('j', 24),
            "AIza" + new string('k', 30),
            "vck_" + new string('l', 24),
            "AKIA" + new string('M', 16),
            "ASIA" + new string('N', 16),
            "AWS_SECRET_ACCESS_KEY=" + new string('P', 40),
            "xoxb-" + new string('1', 16),
            "xoxa-" + new string('2', 16),
            "xoxp-" + new string('3', 16),
            "xoxr-" + new string('4', 16),
            "xoxs-" + new string('5', 16),
            "gsk_" + new string('q', 24),
            "xai-" + new string('r', 24),
            "Bearer " + new string('s', 24),
            "Basic " + new string('t', 24),
            "eyJ" + new string('u', 14) + "." + new string('v', 14) + "." + new string('w', 14),
            "123-45-6789"
        };

        foreach (var secret in cases)
        {
            var input = $"prefix {secret} suffix";
            Assert.That(PrivacyRedactor.ContainsSecret(input), Is.True, $"Expected secret detection for: {secret}");
            var redacted = PrivacyRedactor.Redact(input);
            Assert.That(redacted, Does.Contain(PrivacyRedactor.Replacement), $"Expected [REDACTED] for: {secret}");
            Assert.That(redacted, Does.Not.Contain(secret), $"Secret leaked in output for: {secret}");
        }
    }

    [TestCase("4111 1111 1111 1111")]
    [TestCase("4111-1111-1111-1111")]
    [TestCase("4242 4242 4242 4242")]
    [TestCase("4539 1488 0343 6467")]
    [TestCase("3782 822463 10005")]
    [TestCase("4222222222222")]
    [TestCase("4539148803436467115")]
    public void Redactor_MasksLuhnValidCreditCards(string card)
    {
        var input = $"Card: {card} exp 12/29";
        Assert.That(PrivacyRedactor.PassesLuhn(card), Is.True);
        Assert.That(PrivacyRedactor.ContainsSecret(input), Is.True);
        Assert.That(PrivacyRedactor.Redact(input), Is.EqualTo("Card: [REDACTED] exp 12/29"));
    }

    [TestCase("4111 1111 1111 1112")]
    [TestCase("4539 1488 0343 6468")]
    [TestCase("1234567890123456")]
    [TestCase("0000 0000 0000 0000")]
    [TestCase("2026 1230 1056 0001")]
    public void Redactor_IgnoresInvalidOrNonCardNumbers(string value)
    {
        var input = $"Ref: {value}";
        Assert.That(PrivacyRedactor.ContainsSecret(input), Is.False);
        Assert.That(PrivacyRedactor.Redact(input), Is.EqualTo(input));
    }

    [TestCase("task-management-overview")]
    [TestCase("task-management-overview-section-details")]
    [TestCase("risk-or-v1-assessment-report-final")]
    [TestCase("Save changes")]
    [TestCase("https://example.com/docs/getting-started")]
    [TestCase("Invoice 1.4539148803436467 total")]
    [TestCase("item_4539148803436467_row")]
    public void Redactor_DoesNotRedactBenignUiText(string text)
    {
        Assert.That(PrivacyRedactor.ContainsSecret(text), Is.False);
        Assert.That(PrivacyRedactor.Redact(text), Is.SameAs(text));
    }

    [Test]
    public void Redactor_RedactElements_ReturnsOriginalWhenClean_AndCopyWhenDirty()
    {
        IReadOnlyList<ScreenElement> clean =
        [
            new(1, "Button", "Save", 10, 20),
            new(2, "Hyperlink", "task-management-overview-long-title", 30, 40)
        ];
        Assert.That(PrivacyRedactor.RedactElements(clean), Is.SameAs(clean));

        var key = "ghp_" + new string('x', 24);
        IReadOnlyList<ScreenElement> dirty =
        [
            new(1, "Button", "Copy", 10, 20),
            new(2, "Edit", $"Token {key}", 30, 40)
        ];
        var result = PrivacyRedactor.RedactElements(dirty);
        Assert.That(result, Is.Not.SameAs(dirty));
        Assert.That(result[0].Name, Is.EqualTo("Copy"));
        Assert.That(result[1].Name, Is.EqualTo("Token [REDACTED]"));
        Assert.That(dirty[1].Name, Does.Contain(key));
    }

    // ---- PrivacyShield ----

    [TestCase("1password", "")]
    [TestCase("1Password.exe", "")]
    [TestCase("bitwarden", "")]
    [TestCase("Bitwarden-Desktop", "")]
    [TestCase("KeePassXC", "")]
    [TestCase("keepass", "")]
    [TestCase("dashlane", "")]
    [TestCase("nordpass", "")]
    [TestCase("protonpass", "")]
    [TestCase("proton pass", "")]
    [TestCase("lastpass", "")]
    [TestCase("enpass", "")]
    [TestCase("roboform", "")]
    [TestCase("keeper", "")]
    [TestCase("chrome", "Bitwarden Vault - Google Chrome")]
    [TestCase("msedge", "Garanti BBVA İnternet Bankacılığı")]
    [TestCase("chrome", "Türkiye İş Bankası Bireysel")]
    [TestCase("chrome", "Ziraat Bankası - Giriş")]
    [TestCase("chrome", "Yapı Kredi İnternet Şubesi")]
    [TestCase("chrome", "QNB Finansbank")]
    [TestCase("chrome", "Papara - Hesabım")]
    [TestCase("chrome", "Binance - BTC/USDT")]
    [TestCase("chrome", "PayPal: Summary")]
    [TestCase("chrome", "login.paypal.com - Sign in")]
    public void Shield_DetectsProtectedWindows(string processName, string windowTitle)
    {
        Assert.That(PrivacyShield.IsProtectedWindow(processName, windowTitle), Is.True);
    }

    [TestCase("notepad", "Untitled - Notepad")]
    [TestCase("code", "PrivacyShield.cs - Visual Studio Code")]
    [TestCase("chrome", "Settings - Google Chrome")]
    [TestCase("chrome", "Otherwise great article")]
    [TestCase("chrome", "Purchased items list")]
    [TestCase("chrome", "notpaypal.com - Review")]
    [TestCase("bookkeeper", "Ledger notes")]
    public void Shield_AllowsNormalWindows(string processName, string windowTitle)
    {
        Assert.That(PrivacyShield.IsProtectedWindow(processName, windowTitle), Is.False);
    }

    [TestCase("paypal.com", true)]
    [TestCase("foo.paypal.com", true)]
    [TestCase("WWW.PAYPAL.COM.", true)]
    [TestCase("https://sub.paypal.com/login", true)]
    [TestCase("notpaypal.com", false)]
    [TestCase("paypal.com.evil.com", false)]
    [TestCase("garantibbva.com.tr", true)]
    [TestCase("sub.garantibbva.com.tr", true)]
    [TestCase("isbank.com.tr", true)]
    [TestCase("isbankasi.com.tr", true)]
    [TestCase("ziraatbank.com.tr", true)]
    [TestCase("akbank.com", true)]
    [TestCase("yapikredi.com.tr", true)]
    [TestCase("qnbfinansbank.com", true)]
    [TestCase("vakifbank.com.tr", true)]
    [TestCase("halkbank.com.tr", true)]
    [TestCase("denizbank.com", true)]
    [TestCase("enpara.com", true)]
    [TestCase("papara.com", true)]
    [TestCase("binance.com", true)]
    [TestCase("coinbase.com", true)]
    [TestCase("kraken.com", true)]
    [TestCase("wise.com", true)]
    [TestCase("revolut.com", true)]
    [TestCase("monzo.com", true)]
    [TestCase("n26.com", true)]
    [TestCase("chase.com", true)]
    [TestCase("bankofamerica.com", true)]
    [TestCase("wellsfargo.com", true)]
    [TestCase("citibank.com", true)]
    [TestCase("hsbc.co.uk", true)]
    [TestCase("barclays.co.uk", true)]
    [TestCase("bitwarden.com", true)]
    [TestCase("1password.com", true)]
    [TestCase("example.com", false)]
    [TestCase("", false)]
    [TestCase(null, false)]
    public void Shield_MatchesProtectedHostsWithSubdomainBoundary(string? host, bool expected)
    {
        Assert.That(PrivacyShield.IsProtectedHost(host), Is.EqualTo(expected));
    }

    [Test]
    public void Shield_MaskRectangles_MasksClampedPixelsAndPreservesOutside()
    {
        using var bitmap = new Bitmap(100, 80, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(bitmap)) g.Clear(Color.White);

        var rects = new[]
        {
            new Rectangle(110, 220, 30, 20), // becomes (10,20,30,20) after subtracting origin (100,200)
            new Rectangle(180, 260, 50, 50), // clamped to (80,60,20,20)
            new Rectangle(0, 0, 10, 10)      // outside capture bounds after offset
        };

        PrivacyShield.MaskRectangles(bitmap, rects, new Point(100, 200));

        var inside = bitmap.GetPixel(25, 30);
        var clamped = bitmap.GetPixel(95, 75);
        var outside = bitmap.GetPixel(5, 5);

        Assert.That(inside.R, Is.LessThan(40));
        Assert.That(inside.G, Is.LessThan(40));
        Assert.That(inside.B, Is.LessThan(45));
        Assert.That(clamped.R, Is.LessThan(40));
        Assert.That(outside.R, Is.GreaterThan(240));
        Assert.That(outside.G, Is.GreaterThan(240));
        Assert.That(outside.B, Is.GreaterThan(240));
    }

    [Test]
    public void Shield_CreateRedactedPlaceholderJpeg_ProducesValidDarkJpeg()
    {
        var bytes = PrivacyShield.CreateRedactedPlaceholderJpeg(640, 360, "Bitwarden");
        Assert.That(bytes.Length, Is.GreaterThan(500));
        Assert.That(bytes[0], Is.EqualTo(0xFF));
        Assert.That(bytes[1], Is.EqualTo(0xD8));
        Assert.That(bytes[^2], Is.EqualTo(0xFF));
        Assert.That(bytes[^1], Is.EqualTo(0xD9));

        using var ms = new MemoryStream(bytes);
        using var img = new Bitmap(ms);
        Assert.That(img.Width, Is.EqualTo(640));
        Assert.That(img.Height, Is.EqualTo(360));
        var corner = img.GetPixel(4, 4);
        Assert.That(corner.R, Is.LessThan(40));
        Assert.That(corner.G, Is.LessThan(40));
        Assert.That(corner.B, Is.LessThan(45));
    }

    // ---- SpendingGuard ----

    [Test]
    public void SpendingGuard_DefaultLimitAndPersistenceAndRollover()
    {
        Assert.That(SpendingGuard.DefaultDailyLimitUsd, Is.EqualTo(5.0));

        var file = Path.Combine(_tempDir, "spend.json");
        var today = new DateOnly(2026, 12, 30);
        var guard = new SpendingGuard(file, () => today);

        Assert.That(guard.TodaySpend(), Is.EqualTo(0.0));
        guard.Record(double.NaN);
        guard.Record(double.PositiveInfinity);
        guard.Record(double.NegativeInfinity);
        guard.Record(0);
        guard.Record(-1.25);
        Assert.That(guard.TodaySpend(), Is.EqualTo(0.0));

        guard.Record(1.50);
        guard.Record(0.75);
        Assert.That(guard.TodaySpend(), Is.EqualTo(2.25).Within(1e-9));

        // Reload from disk.
        var reloaded = new SpendingGuard(file, () => today);
        Assert.That(reloaded.TodaySpend(), Is.EqualTo(2.25).Within(1e-9));

        // Day rollover.
        today = today.AddDays(1);
        Assert.That(reloaded.TodaySpend(), Is.EqualTo(0.0));
        reloaded.Record(3.00);
        Assert.That(reloaded.TodaySpend(), Is.EqualTo(3.00).Within(1e-9));
        Assert.That(reloaded.TotalSpend(1), Is.EqualTo(3.00).Within(1e-9));
        Assert.That(reloaded.TotalSpend(2), Is.EqualTo(5.25).Within(1e-9));
        Assert.That(reloaded.TotalSpend(30), Is.EqualTo(5.25).Within(1e-9));
    }

    [Test]
    public void SpendingGuard_PrunesEntriesOlderThan90DaysOnSave()
    {
        var file = Path.Combine(_tempDir, "prune.json");
        var today = new DateOnly(2026, 12, 30);
        File.WriteAllText(file, JsonSerializer.Serialize(new Dictionary<string, double>
        {
            [today.AddDays(-91).ToString("yyyy-MM-dd")] = 10.0,
            [today.AddDays(-90).ToString("yyyy-MM-dd")] = 4.0,
            [today.AddDays(-1).ToString("yyyy-MM-dd")] = 1.0
        }));

        var guard = new SpendingGuard(file, () => today);
        guard.Record(0.5);

        var saved = JsonSerializer.Deserialize<Dictionary<string, double>>(File.ReadAllText(file))!;
        Assert.That(saved.ContainsKey(today.AddDays(-91).ToString("yyyy-MM-dd")), Is.False);
        Assert.That(saved.ContainsKey(today.AddDays(-90).ToString("yyyy-MM-dd")), Is.True);
        Assert.That(saved.ContainsKey(today.AddDays(-1).ToString("yyyy-MM-dd")), Is.True);
        Assert.That(saved[today.ToString("yyyy-MM-dd")], Is.EqualTo(0.5).Within(1e-9));
    }

    [Test]
    public void SpendingGuard_ChecksLimitsAndFormatsMessagesInBothLanguages()
    {
        var file = Path.Combine(_tempDir, "limit.json");
        var today = new DateOnly(2026, 12, 30);
        var guard = new SpendingGuard(file, () => today);

        guard.Record(4.99);
        Assert.That(guard.IsDailyLimitReached(5.0), Is.False);
        guard.Record(0.01);
        Assert.That(guard.IsDailyLimitReached(5.0), Is.True);
        Assert.That(guard.IsDailyLimitReached(5.0, extraAllowedToday: 1.0), Is.False);
        Assert.That(guard.IsDailyLimitReached(0), Is.False);
        Assert.That(guard.IsDailyLimitReached(-2), Is.False);

        Texts.Language = Texts.English;
        Assert.That(SpendingGuard.DailyLimitMessage(5.0, 5.0), Is.EqualTo("Daily spending limit reached ($5.00 / $5.00)."));
        Texts.Language = Texts.Turkish;
        Assert.That(SpendingGuard.DailyLimitMessage(5.0, 5.0), Is.EqualTo("Günlük harcama sınırına ulaşıldı ($5.00 / $5.00)."));
    }

    [Test]
    public void SpendingGuard_HandlesCorruptJsonGracefully()
    {
        var file = Path.Combine(_tempDir, "corrupt.json");
        File.WriteAllText(file, "{ not valid json");
        var guard = new SpendingGuard(file, () => new DateOnly(2026, 12, 30));
        Assert.That(guard.TodaySpend(), Is.EqualTo(0.0));
        guard.Record(1.25);
        Assert.That(guard.TodaySpend(), Is.EqualTo(1.25).Within(1e-9));
    }
}
