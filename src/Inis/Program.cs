using System.Text;
using Inis;

Console.OutputEncoding = Encoding.UTF8;
Console.InputEncoding = Encoding.Unicode;

string Option(string name, string fallback)
{
    int i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : fallback;
}

var modelId = Option("--model", "anthropic/claude-haiku-5.5");
var pictures = args.Contains("--kare");
if (!double.TryParse(Option("--butce", "0.50"), System.Globalization.CultureInfo.InvariantCulture, out var budget) || budget <= 0)
{
    Console.WriteLine("--butce için 0.50 gibi bir sayı yaz.");
    return;
}

// Yes/no, warning, "no" preselected, in front of everything.
bool Ask(string question) => Native.MessageBox(IntPtr.Zero, question, "İniş - onay", 0x4 | 0x30 | 0x100 | 0x10000 | 0x40000) == 6;
var desktop = new WindowsDesktop(Ask);

if (args.Contains("kontrol"))
{
    var clock = System.Diagnostics.Stopwatch.StartNew();
    var view = await desktop.LookAsync(CancellationToken.None);
    Console.WriteLine($"Ekran {view.Width}x{view.Height}, {view.Jpeg.Length / 1024} KB, {view.Elements.Count} öğe, {clock.ElapsedMilliseconds} ms");
    Console.WriteLine($"Öndeki pencere: {Native.ProcessName(Native.GetForegroundWindow())} {ElementReader.LastError}");
    // Reads names in other open windows too, without touching them.
    foreach (var process in System.Diagnostics.Process.GetProcesses().Where(p => p.MainWindowHandle != IntPtr.Zero))
    {
        clock.Restart();
        var found = await ElementReader.ReadAsync(process.MainWindowHandle, 100_000, 100_000, 1, CancellationToken.None);
        Console.WriteLine($"  {process.ProcessName}: {found.Count} öğe, {clock.ElapsedMilliseconds} ms {ElementReader.LastError}");
        await Task.Delay(1500);
    }
    return;
}

CancellationTokenSource? running = null;
_ = new EscapeStop(() => { try { running?.Cancel(); } catch (ObjectDisposedException) { } });
using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };

Console.WriteLine($"İniş 0.1 | model: {modelId} | iş başına en fazla {budget:0.00} dolar");
Console.WriteLine("İşi yaz ve Enter'a bas. Durdurmak için Esc'ye iki kez bas. Diğer komutlar: anahtar, çıkış");
Console.WriteLine("Çalışırken ekranın OpenRouter üzerinden modele gider; özel pencereleri kapat.\n");

while (true)
{
    Console.Write("> ");
    var goal = Console.ReadLine()?.Trim();
    if (goal is null || goal.ToLowerInvariant() is "çıkış" or "cikis" or "exit") return;
    if (goal.Length == 0) continue;
    if (goal.ToLowerInvariant() == "anahtar") { ReadKey(); continue; }
    if ((KeyStore.Load() ?? ReadKey()) is not { } key) continue;

    using var stop = running = new CancellationTokenSource();
    var log = new FileRunLog(pictures);
    var own = Native.GetForegroundWindow();
    bool minimized = SafetyRules.IsTerminal(Native.ProcessName(own)) || Native.WindowTitle(own).Contains("Inis");
    if (minimized) { Native.ShowWindow(own, 6); await Task.Delay(400); }
    try
    {
        var runner = new TaskRunner(new OpenRouterModel(http, key, modelId), desktop, log, new Limits(Dollars: budget), Console.WriteLine);
        var result = await runner.RunAsync(goal, stop.Token);
        var title = result.Ending switch
        {
            Ending.Finished => "BİTTİ",
            Ending.NeedsUser => "SENİ BEKLİYOR",
            Ending.Unconfirmed => "TAMAMLANAMADI",
            Ending.LimitReached => "SINIRA GELDİ",
            Ending.Stopped => "DURDURULDU",
            _ => "HATA"
        };
        Console.WriteLine($"\n{title}: {result.Message}");
        Console.WriteLine($"{result.Turns} adım, {result.Duration:mm\\:ss}, {result.Cost:0.0000} dolar | kayıt: {log.Folder}\n");
    }
    catch (Exception error)
    {
        log.Write("crash", new { error = error.ToString() });
        Console.WriteLine($"\nBEKLENMEYEN HATA: {error.Message}\nKayıt: {log.Folder}\n");
    }
    finally
    {
        running = null;
        if (ElementReader.LastError.Length > 0) log.Write("element_error", new { ElementReader.LastError });
        if (minimized) Native.ShowWindow(own, 9);
        System.Media.SystemSounds.Asterisk.Play();
    }
}

static string? ReadKey()
{
    Console.Write("OpenRouter anahtarını yapıştır ve Enter'a bas (ekranda görünmez): ");
    var text = new StringBuilder();
    while (Console.ReadKey(intercept: true) is var k && k.Key != ConsoleKey.Enter)
    {
        if (k.Key == ConsoleKey.Backspace) { if (text.Length > 0) text.Length--; }
        else if (k.KeyChar != '\0') text.Append(k.KeyChar);
    }
    Console.WriteLine();
    var key = text.ToString().Trim();
    if (!KeyStore.LooksRight(key))
    {
        Console.WriteLine("Bu bir OpenRouter anahtarına benzemiyor (sk-or- ile başlamalı). Kaydedilmedi.");
        return null;
    }
    KeyStore.Save(key);
    Console.WriteLine("Anahtar bu Windows hesabı için şifrelenip kaydedildi.");
    return key;
}
