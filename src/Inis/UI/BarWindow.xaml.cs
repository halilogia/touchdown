using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Inis.UI;

/// <summary>The bar at the top of the screen: takes the task, shows what is happening, asks for approval and shows the result.</summary>
public partial class BarWindow : Window, IUserSurface
{
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");
    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };

    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private readonly PointerRing _ring = new();
    private readonly Stopwatch _clock = new();
    private AppSettings _settings = AppSettings.Load();
    private IntPtr _handle, _lastOther;
    private CancellationTokenSource? _running;
    private TaskCompletionSource<bool>? _question;
    private Progress _progress = new(Phase.Thinking, 0, 0);
    private bool _closeWhenStopped;

    public BarWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => Prepare();
        Loaded += (_, _) => { Left = SystemParameters.WorkArea.Left + (SystemParameters.WorkArea.Width - ActualWidth) / 2; Top = SystemParameters.WorkArea.Top + 10; Goal.Focus(); };
        Closing += (_, e) =>
        {
            // Let the task release the mouse and write its log before the program ends.
            if (_running is null) return;
            e.Cancel = _closeWhenStopped = true;
            _running.Cancel();
        };
        Closed += (_, _) => _ring.Close();
        _tick.Tick += (_, _) => Tick();
    }

    private void Prepare()
    {
        _handle = new WindowInteropHelper(this).Handle;
        if (!Native.HideFromScreenshots(_handle))
            ShowStatus("Çubuk ekran görüntüsünden gizlenemedi; model onu da görebilir.", "");
        // Ctrl+Alt+Space: Skydive already uses Ctrl+Shift+Space and Benson uses Alt+Space.
        HwndSource.FromHwnd(_handle)!.AddHook(OnMessage);
        Native.RegisterHotKey(_handle, 1, 0x1 | 0x2 | 0x4000, 0x20);
        _ = new EscapeStop(() => Dispatcher.BeginInvoke(() => _running?.Cancel()));
        _ring.Show();
        _tick.Start();
    }

    private IntPtr OnMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == 0x312)
        {
            if (WindowState == WindowState.Minimized || (!IsActive && _running is null)) Open();
            else WindowState = WindowState.Minimized;
            handled = true;
        }
        return IntPtr.Zero;
    }

    public void Open()
    {
        WindowState = WindowState.Normal;
        if (_running is not null) return;
        Activate();
        Goal.Focus();
    }

    private void Tick()
    {
        var front = Native.GetForegroundWindow();
        if (front != IntPtr.Zero && !Native.IsOwnWindow(front) && Native.WindowTitle(front).Length > 0) _lastOther = front;
        if (_running is not null) ShowFacts();
    }

    // ---- running a task ----

    private async Task StartAsync()
    {
        var goal = Goal.Text.Trim();
        if (goal.Length == 0 || _running is not null) return;
        if (KeyStore.Load() is not { } key) { OpenSettings("Önce OpenRouter anahtarını gir."); return; }

        var stop = _running = new CancellationTokenSource();
        var log = new FileRunLog(_settings.KeepPictures);
        _progress = new(Phase.Thinking, 0, 0);
        _clock.Restart();
        ShowWorking(true);
        ShowStatus(goal, "");
        if (_lastOther != IntPtr.Zero) Native.SetForegroundWindow(_lastOther);

        try
        {
            await Task.Delay(300);
            var runner = new TaskRunner(new OpenRouterModel(Http, key, _settings.Model), new WindowsDesktop(this), log,
                new Limits(Dollars: _settings.Budget), p => Dispatcher.BeginInvoke(() => ShowProgress(p)));
            var result = await Task.Run(() => runner.RunAsync(goal, stop.Token));
            ShowResult(result);
        }
        catch (Exception error)
        {
            log.Write("crash", new { error = error.ToString() });
            ShowEnd("Beklenmeyen hata", error.Message, "#FF7A63", $"Kayıt: {log.Folder}");
        }
        finally
        {
            if (ElementReader.LastError.Length > 0) log.Write("element_error", new { ElementReader.LastError });
            _running = null;
            stop.Dispose();
            System.Media.SystemSounds.Asterisk.Play();
            if (_closeWhenStopped) Close();
        }
    }

    internal void ShowProgress(Progress progress)
    {
        if (_running is null) return;
        _progress = progress;
        PhaseText.Text = progress.Phase switch
        {
            Phase.Thinking => "Düşünüyor",
            Phase.Acting => "Yapıyor",
            Phase.Waiting => "Ekranın değişmesini bekliyor",
            _ => "Bitti mi diye kontrol ediyor"
        };
        if (!string.IsNullOrWhiteSpace(progress.Text)) StatusText.Text = progress.Text;
        ShowFacts();
    }

    private void ShowFacts() => Facts.Text = FactLine(_progress.Turn, _clock.Elapsed, _progress.Cost);

    private static string FactLine(int turn, TimeSpan time, double cost) =>
        string.Create(Turkish, $"{turn}. adım  ·  {(int)time.TotalMinutes}:{time.Seconds:00}  ·  {cost:0.000} dolar");

    internal void ShowResult(RunResult result)
    {
        var (title, color) = result.Ending switch
        {
            Ending.Finished => ("Bitti", "#7CCB8B"),
            Ending.NeedsUser => ("Seni bekliyor", "#F2B84B"),
            Ending.Unconfirmed => ("Tamamlanamadı", "#FF7A63"),
            Ending.LimitReached => ("Sınıra geldi", "#F2B84B"),
            Ending.Stopped => ("Durduruldu", "#A9A69E"),
            _ => ("Hata", "#FF7A63")
        };
        ShowEnd(title, result.Message, color, FactLine(result.Turns, result.Duration, result.Cost));
    }

    private void ShowEnd(string title, string message, string color, string facts)
    {
        ShowWorking(false);
        ShowStatus($"{title}: {message}", facts);
        SetDot(color, false);
        Goal.Clear();
    }

    internal void ShowWorking(bool working)
    {
        // While working the bar never takes the keyboard, so typed text goes to the program in front.
        Native.SetExtendedStyle(_handle, Native.NoActivate, working);
        Goal.Visibility = StartButton.Visibility = SettingsButton.Visibility = working ? Visibility.Collapsed : Visibility.Visible;
        PhaseText.Visibility = StopButton.Visibility = working ? Visibility.Visible : Visibility.Collapsed;
        PhaseText.Text = "Ekrana bakıyor";
        SettingsPanel.Visibility = QuestionPanel.Visibility = Visibility.Collapsed;
        ShowHint();
        SetDot("#F2B84B", working);
    }

    private void ShowStatus(string text, string facts)
    {
        StatusText.Text = text;
        Facts.Text = facts;
        StatusPanel.Visibility = Visibility.Visible;
    }

    private void SetDot(string color, bool pulsing)
    {
        Dot.Fill = (Brush)new BrushConverter().ConvertFromString(color)!;
        Dot.BeginAnimation(OpacityProperty, pulsing && SystemParameters.ClientAreaAnimation
            ? new DoubleAnimation(1, 0.3, TimeSpan.FromMilliseconds(700)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever }
            : null);
    }

    // ---- what the desktop needs ----

    public async Task<bool> AskAsync(string question, CancellationToken ct)
    {
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await Dispatcher.InvokeAsync(() =>
        {
            _question = answer;
            WindowState = WindowState.Normal;
            QuestionText.Text = question;
            QuestionPanel.Visibility = Visibility.Visible;
            PhaseText.Text = "Seni bekliyor";
            System.Media.SystemSounds.Exclamation.Play();
        });
        try { return await answer.Task.WaitAsync(ct); }
        finally { await Dispatcher.InvokeAsync(() => { _question = null; QuestionPanel.Visibility = Visibility.Collapsed; }); }
    }

    public IDisposable StepAside()
    {
        Native.SetExtendedStyle(_handle, Native.ClickThrough, true);
        return new Back(() => Native.SetExtendedStyle(_handle, Native.ClickThrough, false));
    }

    public void PointAt(int x, int y) => Dispatcher.BeginInvoke(() => _ring.ShowAt(x, y));

    private sealed class Back(Action undo) : IDisposable { public void Dispose() => undo(); }

    // ---- settings ----

    private void OpenSettings(string problem = "")
    {
        KeyLabel.Text = KeyStore.Load() is null ? "OpenRouter anahtarı" : "OpenRouter anahtarı (kayıtlı; değiştirmek için yenisini yapıştır)";
        KeyBox.Clear();
        ModelBox.Text = _settings.Model;
        BudgetBox.Text = _settings.Budget.ToString("0.00", Turkish);
        PicturesBox.IsChecked = _settings.KeepPictures;
        ShowSettingsError(problem);
        StatusPanel.Visibility = Visibility.Collapsed;
        SettingsPanel.Visibility = Visibility.Visible;
        KeyBox.Focus();
    }

    private void ShowSettingsError(string text)
    {
        SettingsError.Text = text;
        SettingsError.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnSaveSettings(object sender, RoutedEventArgs e)
    {
        var key = KeyBox.Password.Trim();
        if (key.Length > 0 && !KeyStore.LooksRight(key)) { ShowSettingsError("Bu bir OpenRouter anahtarına benzemiyor; sk-or- ile başlamalı."); return; }
        if (!double.TryParse(BudgetBox.Text.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var budget) || budget is <= 0 or > 20)
        { ShowSettingsError("Dolar sınırı 0 ile 20 arasında bir sayı olmalı, örneğin 0,50."); return; }
        if (!ModelBox.Text.Contains('/')) { ShowSettingsError("Model adı anthropic/claude-haiku-5.5 biçiminde olmalı."); return; }

        try
        {
            if (key.Length > 0) KeyStore.Save(key);
            _settings = new AppSettings(ModelBox.Text.Trim(), budget, PicturesBox.IsChecked == true);
            _settings.Save();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { ShowSettingsError($"Kaydedilemedi: {error.Message}"); return; }
        KeyBox.Clear();
        SettingsPanel.Visibility = Visibility.Collapsed;
        Goal.Focus();
    }

    private void OnSettings(object sender, RoutedEventArgs e)
    {
        if (SettingsPanel.Visibility == Visibility.Visible) SettingsPanel.Visibility = Visibility.Collapsed;
        else OpenSettings();
    }

    private void OnPickModel(object sender, RoutedEventArgs e) => ModelBox.Text = (string)((Button)sender).Tag;

    // ---- buttons ----

    private async void OnStart(object sender, RoutedEventArgs e) => await StartAsync();

    private async void OnGoalKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await StartAsync();
    }

    private void OnGoalChanged(object sender, TextChangedEventArgs e) => ShowHint();

    private void ShowHint() => Hint.Visibility = Goal.Text.Length == 0 && Goal.Visibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;

    private void OnStop(object sender, RoutedEventArgs e) { PhaseText.Text = "Duruyor"; _running?.Cancel(); }
    private void OnAllow(object sender, RoutedEventArgs e) => _question?.TrySetResult(true);
    private void OnRefuse(object sender, RoutedEventArgs e) => _question?.TrySetResult(false);
    private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnClose(object sender, RoutedEventArgs e) => Close();
    private void OnDrag(object sender, MouseButtonEventArgs e) { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); }
}
