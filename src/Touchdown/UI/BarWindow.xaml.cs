using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Touchdown.Speech;

namespace Touchdown.UI;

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
    private readonly VoiceInput _voice = new();
    private Listening? _listening;

    /// <summary>One round of listening. Done keeps the text, Cancel throws it away.</summary>
    private sealed class Listening
    {
        public readonly CancellationTokenSource Done = new(), Cancel = new();
        public bool StartsTask = true;
    }

    public BarWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => Prepare();
        Loaded += (_, _) => { Left = SystemParameters.WorkArea.Left + (SystemParameters.WorkArea.Width - ActualWidth) / 2; Top = SystemParameters.WorkArea.Top + 10; Goal.Focus(); };
        Closing += (_, e) =>
        {
            _listening?.Cancel.Cancel();
            // Let the task release the mouse and write its log before the program ends.
            if (_running is null) return;
            e.Cancel = _closeWhenStopped = true;
            _running.Cancel();
        };
        Closed += (_, _) => { _ring.Close(); _voice.Dispose(); };
        _tick.Tick += (_, _) => Tick();
    }

    private void Prepare()
    {
        _handle = new WindowInteropHelper(this).Handle;
        if (!Native.HideFromScreenshots(_handle))
            ShowStatus("Çubuk ekran görüntüsünden gizlenemedi; model onu da görebilir.", "");
        HwndSource.FromHwnd(_handle)!.AddHook(OnMessage);
        if (!SetShortcut(_settings.Shortcut))
            ShowStatus("Kısayolu başka bir program kullanıyor. Ayarlardan diğerini seçebilirsin.", "");
        _ = new EscapeStop(() => Dispatcher.BeginInvoke(() => _running?.Cancel()));
        _ring.Show();
        _tick.Start();
    }

    private IntPtr OnMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == 0x312)
        {
            OnShortcut();
            handled = true;
        }
        return IntPtr.Zero;
    }

    /// <summary>Opens the bar and listens at once; pressed again it starts what was said. During a task it shows or hides the bar.</summary>
    private async void OnShortcut()
    {
        if (_running is not null) { WindowState = WindowState == WindowState.Minimized ? WindowState.Normal : WindowState.Minimized; return; }
        Open();
        await ToggleListeningAsync();
    }

    private bool SetShortcut(string shortcut)
    {
        Native.UnregisterHotKey(_handle, 1);
        uint second = shortcut == AppSettings.SkydiveShortcut ? 0x4u : 0x1u; // Shift or Alt, beside Ctrl
        return Native.RegisterHotKey(_handle, 1, 0x2 | second | 0x4000, 0x20);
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

    // ---- speaking ----

    private async Task ToggleListeningAsync()
    {
        if (_listening is not null) { _listening.Done.Cancel(); return; }
        if (_running is not null) return;
        if (KeyStore.Load() is null) { OpenSettings("Önce OpenRouter anahtarını gir."); return; }

        var round = _listening = new Listening();
        var before = Goal.Text.Trim();
        string Whole(string said) => before.Length == 0 ? said : $"{before} {said}".Trim();
        string said = "";
        ShowListening(true);
        try
        {
            if (!SpeechModel.IsInstalled(SpeechModel.DefaultFolder))
            {
                Hint.Text = "Konuşma dosyası hazırlanıyor…";
                await SpeechModel.InstallAsync(Http, SpeechModel.DefaultFolder,
                    mb => Dispatcher.BeginInvoke(() => { if (_listening == round) ShowStatus($"Türkçe konuşma dosyası bir kez iniyor: {mb:0} / 68 MB", SpeechModel.Credit); }), round.Cancel.Token);
                Hint.Text = "Dinliyorum…";
            }
            ShowStatus("Durunca başlarım. Vazgeçmek için Esc, düzeltmek için yazıya tıkla.", SpeechModel.Credit);
            said = await _voice.ListenAsync(SpeechModel.DefaultFolder, (text, level) => Dispatcher.BeginInvoke(() =>
            {
                if (_listening != round || round.Done.IsCancellationRequested) return;
                Goal.Text = Whole(text);
                Goal.CaretIndex = Goal.Text.Length;
                Dot.RenderTransform = new ScaleTransform(1 + level * 0.3, 1 + level * 0.3);
            }), round.Done.Token, round.Cancel.Token);
            Goal.Text = Whole(said);
            Goal.CaretIndex = Goal.Text.Length;
            StatusPanel.Visibility = Visibility.Collapsed;
            if (said.Length == 0) ShowStatus("Bir şey duymadım. Mikrofonun açık olduğunu kontrol edip yeniden dene.", "");
        }
        catch (OperationCanceledException) { Goal.Text = before; StatusPanel.Visibility = Visibility.Collapsed; }
        catch (HttpRequestException) { ShowStatus("Konuşma dosyası indirilemedi. İnternetini kontrol edip yeniden dene.", ""); }
        catch (Exception error) { ShowStatus($"Dinleyemedim: {error.Message}", ""); }
        finally
        {
            _listening = null;
            ShowListening(false);
        }
        if (said.Length > 0 && round is { StartsTask: true, Cancel.IsCancellationRequested: false }) await StartAsync(spoken: true);
    }

    private void ShowListening(bool on)
    {
        Goal.IsReadOnly = on;
        Hint.Text = on ? "Dinliyorum…" : "Ne yapayım?";
        MicButton.Foreground = on ? (Brush)FindResource("Amber") : Foreground;
        MicButton.ToolTip = on ? "Bitir ve başlat" : "Konuş";
        SettingsPanel.Visibility = Visibility.Collapsed;
        Dot.RenderTransform = Transform.Identity;
        SetDot(on ? "#F2B84B" : "#A9A69E", false);
    }

    /// <summary>Keeps what was heard in the field so the user can correct it before starting.</summary>
    private void StopListeningToEdit()
    {
        _listening!.StartsTask = false;
        _listening.Done.Cancel();
    }

    // ---- running a task ----

    private async Task StartAsync(bool spoken = false)
    {
        if (_listening is not null) { _listening.Done.Cancel(); return; }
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
            var result = await Task.Run(() => runner.RunAsync(spoken ? goal + TaskRunner.SpokenNote : goal, stop.Token));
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
        Goal.Visibility = StartButton.Visibility = MicButton.Visibility = SettingsButton.Visibility = working ? Visibility.Collapsed : Visibility.Visible;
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
        SkydiveShortcut.IsChecked = _settings.Shortcut == AppSettings.SkydiveShortcut;
        OwnShortcut.IsChecked = !SkydiveShortcut.IsChecked;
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

        var shortcut = SkydiveShortcut.IsChecked == true ? AppSettings.SkydiveShortcut : AppSettings.OwnShortcut;
        if (!SetShortcut(shortcut))
        {
            SetShortcut(_settings.Shortcut);
            ShowSettingsError("Bu kısayolu şu an başka bir program kullanıyor. Skydive açıksa önce onu kapat ya da diğer kısayolu seç.");
            return;
        }

        try
        {
            if (key.Length > 0) KeyStore.Save(key);
            _settings = new AppSettings(ModelBox.Text.Trim(), budget, PicturesBox.IsChecked == true, shortcut);
            _settings.Save();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { ShowSettingsError($"Kaydedilemedi: {error.Message}"); return; }
        KeyBox.Clear();
        SettingsPanel.Visibility = Visibility.Collapsed;
        Goal.Focus();
    }

    private void OnSettings(object sender, RoutedEventArgs e)
    {
        _listening?.Cancel.Cancel();
        if (SettingsPanel.Visibility == Visibility.Visible) SettingsPanel.Visibility = Visibility.Collapsed;
        else OpenSettings();
    }

    private void OnPickModel(object sender, RoutedEventArgs e) => ModelBox.Text = (string)((Button)sender).Tag;

    // ---- buttons ----

    private async void OnStart(object sender, RoutedEventArgs e) => await StartAsync();

    private async void OnGoalKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; await StartAsync(); }
        else if (_listening is null || Keyboard.Modifiers != ModifierKeys.None || e.Key is Key.LeftCtrl or Key.LeftAlt or Key.LeftShift or Key.RightCtrl or Key.RightShift or Key.System) return;
        else if (e.Key == Key.Escape) _listening.Cancel.Cancel();
        else StopListeningToEdit();
    }

    private void OnGoalClick(object sender, MouseButtonEventArgs e) { if (_listening is not null) StopListeningToEdit(); }

    private async void OnMic(object sender, RoutedEventArgs e) { Goal.Focus(); await ToggleListeningAsync(); }

    private void OnGoalChanged(object sender, TextChangedEventArgs e) => ShowHint();

    private void ShowHint() => Hint.Visibility = Goal.Text.Length == 0 && Goal.Visibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;

    private void OnStop(object sender, RoutedEventArgs e) { PhaseText.Text = "Duruyor"; _running?.Cancel(); }
    private void OnAllow(object sender, RoutedEventArgs e) => _question?.TrySetResult(true);
    private void OnRefuse(object sender, RoutedEventArgs e) => _question?.TrySetResult(false);
    private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnClose(object sender, RoutedEventArgs e) => Close();
    private void OnDrag(object sender, MouseButtonEventArgs e) { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); }
}
