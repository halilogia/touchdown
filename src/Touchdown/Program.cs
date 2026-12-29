using System.Diagnostics;
using Touchdown.UI;

namespace Touchdown;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Contains("kontrol"))
        {
            SelfCheckAsync().GetAwaiter().GetResult();
            return;
        }

        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, "Touchdown.Show", out bool first);
        if (!first) { show.Set(); return; }

        KeyStore.AdoptOldFolder();
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            try { new FileRunLog(false).Write("fatal", new { error = e.ExceptionObject?.ToString() ?? "unknown", terminating = e.IsTerminating }); }
            catch (Exception) { }
        };
        var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnMainWindowClose };
        app.DispatcherUnhandledException += (_, e) =>
        {
            try { new FileRunLog(false).Write("crash", new { error = e.Exception.ToString() }); }
            catch (Exception) { }
            System.Windows.MessageBox.Show(T("Beklenmeyen hata: ", "Unexpected error: ") + e.Exception.Message, "Touchdown");
        };
        var bar = new BarWindow();
        var waiting = ThreadPool.RegisterWaitForSingleObject(show, (_, _) => bar.Dispatcher.BeginInvoke(bar.Open), null, -1, false);
        bar.PrepareSpeech();
        app.Run(bar);
        waiting.Unregister(null);
    }

    /// <summary>Reads the screen and the names in open windows without touching anything.</summary>
    private static async Task SelfCheckAsync()
    {
        var clock = Stopwatch.StartNew();
        var view = await new WindowsDesktop(null!).LookAsync(CancellationToken.None);
        Console.WriteLine($"Screen {view.Width}x{view.Height}, {view.Jpeg.Length / 1024} KB, {view.Elements.Count} elements, {clock.ElapsedMilliseconds} ms {ElementReader.LastError}");
        foreach (var model in new[] { Speech.SpeechModel.Turkish, Speech.SpeechModel.English }.Where(m => m.IsInstalled))
        {
            clock.Restart();
            using var recognizer = new Speech.SpeechRecognizer(model);
            using var utterance = recognizer.Begin();
            utterance.Finish();
            Console.WriteLine($"Speech {model.Language}: works, {clock.ElapsedMilliseconds} ms");
        }
        foreach (var process in Process.GetProcesses().Where(p => p.MainWindowHandle != IntPtr.Zero))
        {
            clock.Restart();
            var found = await ElementReader.ReadAsync(process.MainWindowHandle, 100_000, 100_000, 1, CancellationToken.None);
            Console.WriteLine($"  {process.ProcessName}: {found.Count} elements, {clock.ElapsedMilliseconds} ms {ElementReader.LastError}");
        }
    }
}
