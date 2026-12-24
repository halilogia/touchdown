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
    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };

    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private readonly PointerRing _ring = new();
    private readonly DrawingLayer _drawings = new();
    private readonly Stopwatch _clock = new();
    private AppSettings _settings = AppSettings.Load();
    private IntPtr _handle, _lastOther;
    private CancellationTokenSource? _running;
    private TaskCompletionSource<bool>? _question;
    private Progress _progress = new(Phase.Thinking, 0, 0);
    private bool _closeWhenStopped;
    private readonly VoiceInput _voice = new();
    private Listening? _listening;
    private TaskRunner? _runner;
    private CancellationTokenSource? _following;
    private Task _followed = Task.CompletedTask;

    /// <summary>One round of listening. Done keeps the text, Cancel throws it away.</summary>
    private sealed class Listening
    {
        public readonly CancellationTokenSource Done = new(), Cancel = new();
        public bool StartsTask = true;
    }

    public BarWindow()
    {
        InitializeComponent();
        Texts.Language = _settings.Language ?? SystemDefault;
        ShowTexts();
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
        Closed += (_, _) => { _ring.Close(); _drawings.Close(); _voice.Dispose(); };
        _tick.Tick += (_, _) => Tick();
    }

    internal void ShowTexts()
    {
        void Name(FrameworkElement part, string text, bool tip = true)
        {
            System.Windows.Automation.AutomationProperties.SetName(part, text);
            if (tip) part.ToolTip = text;
        }
        Name(CloseButton, T("Kapat", "Close"));
        Name(MinimizeButton, T("Küçült", "Minimize"));
        Name(SettingsButton, T("Ayarlar", "Settings"));
        Name(MicButton, T("Konuş", "Speak"));
        SpeechButton.Content = Speech.Language.ToUpperInvariant();
        Name(SpeechButton, Speech == SpeechModel.Turkish ? T("Türkçe dinliyorum; İngilizce için tıkla", "I listen in Turkish; click for English") : T("İngilizce dinliyorum; Türkçe için tıkla", "I listen in English; click for Turkish"));
        Name(Goal, T("Yapılacak iş", "Task"), false);
        Name(KeyBox, T("OpenRouter anahtarı", "OpenRouter key"), false);
        Name(BudgetBox, T("İş başına en fazla dolar", "Most dollars per task"), false);
        StartButton.Content = T("Başlat", "Start");
        StopButton.Content = T("Durdur", "Stop");
        StopButton.ToolTip = T("Esc'ye iki kez basmak da durdurur", "Pressing Esc twice also stops");
        Hint.Text = IdleHint;
        QuestionTitle.Text = T("Onayın gerekiyor", "Your approval is needed");
        RefuseButton.Content = T("Yapma", "Don't");
        AllowButton.Content = T("İzin ver", "Allow");
        LanguageLabel.Text = T("Dil", "Language");
        BudgetLabel.Text = T("İş başına en fazla (dolar)", "Most per task (dollars)");
        ShortcutLabel.Text = T("Kısayol (çubuğu açar ve dinlemeye başlar)", "Shortcut (opens the bar and starts listening)");
        OwnShortcut.Content = T("Ctrl+Alt+Boşluk", "Ctrl+Alt+Space");
        SkydiveShortcut.Content = T("Ctrl+Shift+Boşluk (Skydive ile aynı)", "Ctrl+Shift+Space (same as Skydive)");
        PicturesBox.Content = T("Her adımın ekran görüntüsünü bu bilgisayarda sakla", "Keep a screenshot of every step on this PC");
        SaveButton.Content = T("Kaydet", "Save");
        PrivacyText.Text = T(
            "Çalışırken ana ekranının görüntüsü OpenRouter üzerinden modele gider. Sesin bu bilgisayarda yazıya çevrilir ve saklanmaz. Konuşma tanıma: ",
            "While working, pictures of your main screen go to the model through OpenRouter. Speech is turned into text on this PC and not kept. Speech recognition: ") + $"{SpeechModel.Turkish.Credit}, {SpeechModel.English.Credit}";
    }

    private static string IdleHint => T("Ne yapayım?", "What should I do?");
    private static string ListeningHint => T("Dinliyorum…", "Listening…");
    /// <summary>The language that is spoken. It follows the language of the bar until the user chooses another.</summary>
    private SpeechModel Speech => SpeechModel.For(_settings.Speech ?? Texts.Language);
    private static string KeyFirst => T("Önce OpenRouter anahtarını gir.", "Enter your OpenRouter key first.");

    private void Prepare()
    {
        _handle = new WindowInteropHelper(this).Handle;
        if (!Native.HideFromScreenshots(_handle))
            ShowStatus(T("Çubuk ekran görüntüsünden gizlenemedi; model onu da görebilir.", "The bar could not be hidden from screenshots; the model may see it too."), "");
        HwndSource.FromHwnd(_handle)!.AddHook(OnMessage);
        if (!SetShortcut(_settings.Shortcut))
            ShowStatus(T("Kısayolu başka bir program kullanıyor. Ayarlardan diğerini seçebilirsin.", "Another program uses the shortcut. You can choose the other one in settings."), "");
        _ = new EscapeStop(ClearDrawings, () => Dispatcher.BeginInvoke(() => _running?.Cancel()));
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
        if (KeyStore.Load() is null) { OpenSettings(KeyFirst); return; }

        var round = _listening = new Listening();
        var model = Speech;
        var before = Goal.Text.Trim();
        string Whole(string said) => before.Length == 0 ? said : $"{before} {said}".Trim();
        string said = "";
        ShowListening(true);
        try
        {
            if (!model.IsInstalled)
            {
                Hint.Text = T("Konuşma dosyası hazırlanıyor…", "Preparing the speech file…");
                await model.InstallAsync(Http,
                    mb => Dispatcher.BeginInvoke(() => { if (_listening == round) ShowStatus(T($"Konuşma dosyası bir kez iniyor: {mb:0} / 68 MB", $"Downloading the speech file once: {mb:0} / 68 MB"), model.Credit); }), round.Cancel.Token);
                Hint.Text = ListeningHint;
            }
            ShowStatus(T("Durunca başlarım. Vazgeçmek için Esc, düzeltmek için yazıya tıkla.", "I start when you stop talking. Esc cancels, click the text to correct it."), model.Credit);
            said = await _voice.ListenAsync(model, (text, level) => Dispatcher.BeginInvoke(() =>
            {
                if (_listening != round || round.Done.IsCancellationRequested) return;
                Goal.Text = Whole(text);
                Goal.CaretIndex = Goal.Text.Length;
                Dot.RenderTransform = new ScaleTransform(1 + level * 0.3, 1 + level * 0.3);
            }), round.Done.Token, round.Cancel.Token);
            Goal.Text = Whole(said);
            Goal.CaretIndex = Goal.Text.Length;
            StatusPanel.Visibility = Visibility.Collapsed;
            if (said.Length == 0) ShowStatus(T("Bir şey duymadım. Mikrofonun açık olduğunu kontrol edip yeniden dene.", "I did not hear anything. Check that the microphone is on and try again."), "");
        }
        catch (OperationCanceledException) { Goal.Text = before; StatusPanel.Visibility = Visibility.Collapsed; }
        catch (HttpRequestException) { ShowStatus(T("Konuşma dosyası indirilemedi. İnternetini kontrol edip yeniden dene.", "The speech file could not be downloaded. Check your connection and try again."), ""); }
        catch (Exception error) { ShowStatus(T("Dinleyemedim: ", "Could not listen: ") + error.Message, ""); }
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
        SpeechButton.IsEnabled = !on;
        Hint.Text = on ? ListeningHint : IdleHint;
        MicButton.Foreground = on ? (Brush)FindResource("Amber") : Foreground;
        MicButton.ToolTip = on ? T("Bitir ve başlat", "Finish and start") : T("Konuş", "Speak");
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

    /// <summary>Listens while a task runs. Uses no model and costs nothing until something is said.</summary>
    private void SetFollowing(bool on)
    {
        if (on == _following is not null) return;
        if (on)
        {
            var stop = _following = new CancellationTokenSource();
            _followed = FollowAsync(_followed, stop.Token);
        }
        else
        {
            _following!.Cancel();
            _following = null;
        }
        ShowFollowing();
    }

    private void ShowFollowing()
    {
        bool on = _following is not null;
        MicButton.Foreground = on ? (Brush)FindResource("Amber") : Foreground;
        MicButton.ToolTip = on ? T("Dinliyorum; kapatmak için tıkla", "Listening; click to turn off") : T("Çalışırken beni dinle", "Listen while working");
        var stop = Speech == SpeechModel.Turkish ? "dur" : "stop";
        ShowHeard(on ? T($"Dinliyorum: ekleme yapabilir veya \"{stop}\" diyebilirsin.", $"Listening: add something, or say \"{stop}\" to stop.") : "");
    }

    private void ShowHeard(string text)
    {
        HeardText.Text = text;
        HeardText.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task FollowAsync(Task before, CancellationToken stop)
    {
        await before;
        try
        {
            var model = Speech;
            if (!model.IsInstalled) await model.InstallAsync(Http, _ => { }, stop);
            await _voice.FollowAsync(model, text => Dispatcher.BeginInvoke(() => { if (!stop.IsCancellationRequested) Heard(text); }), stop);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (!stop.IsCancellationRequested)
        {
            // The task goes on without the microphone.
            SetFollowing(false);
            ShowHeard(T("Dinleyemedim: ", "Could not listen: ") + error.Message);
        }
        catch (Exception) { }
    }

    internal void Heard(string text)
    {
        if (_running is null) return;
        if (SpokenWords.IsStop(text)) { ShowHeard($"“{text}”"); _running.Cancel(); }
        else if (_question is not null && SpokenWords.IsRefusal(text)) _question.TrySetResult(false);
        else if (SpokenWords.IsInstruction(text)) { ShowHeard($"“{text}”"); _runner?.Tell(text); }
    }

    // ---- running a task ----

    private async Task StartAsync(bool spoken = false)
    {
        if (_listening is not null) { _listening.Done.Cancel(); return; }
        var goal = Goal.Text.Trim();
        if (goal.Length == 0 || _running is not null) return;
        if (KeyStore.Load() is not { } key) { OpenSettings(KeyFirst); return; }

        var stop = _running = new CancellationTokenSource();
        var log = new FileRunLog(_settings.KeepPictures);
        _progress = new(Phase.Thinking, 0, 0);
        _clock.Restart();
        _drawings.Clear();
        ShowWorking(true);
        ShowStatus(goal, "");
        if (_lastOther != IntPtr.Zero) Native.SetForegroundWindow(_lastOther);

        try
        {
            await Task.Delay(300);
            var runner = new TaskRunner(new OpenRouterModel(Http, key, _settings.Model), new WindowsDesktop(this), log,
                new Limits(Dollars: _settings.Budget), p => Dispatcher.BeginInvoke(() => ShowProgress(p)));
            _runner = runner;
            if (spoken) SetFollowing(true);
            var result = await Task.Run(() => runner.RunAsync(spoken ? goal + TaskRunner.SpokenNote : goal, stop.Token));
            ShowResult(result);
        }
        catch (Exception error)
        {
            log.Write("crash", new { error = error.ToString() });
            ShowEnd(T("Beklenmeyen hata", "Unexpected error"), error.Message, "#FF7A63", T("Kayıt: ", "Log: ") + log.Folder);
        }
        finally
        {
            if (ElementReader.LastError.Length > 0) log.Write("element_error", new { ElementReader.LastError });
            SetFollowing(false);
            await _followed; // the microphone must be closed before the program may end
            _runner = null;
            _running = null;
            MicButton.ToolTip = T("Konuş", "Speak");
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
            Phase.Thinking => T("Düşünüyor", "Thinking"),
            Phase.Acting => T("Yapıyor", "Working"),
            Phase.Waiting => T("Ekranın değişmesini bekliyor", "Waiting for the screen"),
            _ => T("Bitti mi diye kontrol ediyor", "Checking whether it is finished")
        };
        if (!string.IsNullOrWhiteSpace(progress.Text)) StatusText.Text = progress.Text;
        ShowFacts();
    }

    private void ShowFacts() => Facts.Text = FactLine(_progress.Turn, _clock.Elapsed, _progress.Cost);

    private static string FactLine(int turn, TimeSpan time, double cost) =>
        T(string.Create(Culture, $"{turn}. adım  ·  {(int)time.TotalMinutes}:{time.Seconds:00}  ·  {cost:0.000} dolar"),
          string.Create(Culture, $"Step {turn}  ·  {(int)time.TotalMinutes}:{time.Seconds:00}  ·  ${cost:0.000}"));

    internal void ShowResult(RunResult result)
    {
        var (title, color) = result.Ending switch
        {
            Ending.Finished => (T("Bitti", "Done"), "#7CCB8B"),
            Ending.NeedsUser => (T("Seni bekliyor", "Waiting for you"), "#F2B84B"),
            Ending.Unconfirmed => (T("Tamamlanamadı", "Not completed"), "#FF7A63"),
            Ending.LimitReached => (T("Sınıra geldi", "Limit reached"), "#F2B84B"),
            Ending.Stopped => (T("Durduruldu", "Stopped"), "#A9A69E"),
            _ => (T("Hata", "Error"), "#FF7A63")
        };
        var facts = FactLine(result.Turns, result.Duration, result.Cost);
        ShowEnd(title, result.Message, color, facts);
        if (result.Ending is not (Ending.Finished or Ending.Stopped)) return;
        // Good news needs no place in the bar: it hangs below it as a bubble for a while and stays in the logo's tooltip.
        StatusPanel.Visibility = Visibility.Collapsed;
        Dot.ToolTip = $"{result.Message}\n{facts}";
        if (result.Ending == Ending.Finished && !_drawings.IsVisible && result.Message.Length > 0 && Native.GetWindowRect(_handle, out var bar))
        {
            var text = result.Message.Length > 700 ? result.Message[..700] + "…" : result.Message;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                if (_running is null && Native.GetWindowRect(_handle, out bar)) _drawings.Draw(new Drawing("bubble", (bar.Left + bar.Right) / 2.0, bar.Bottom, 0, 0, text));
            });
        }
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
        Goal.Visibility = StartButton.Visibility = SettingsButton.Visibility = SpeechButton.Visibility = working ? Visibility.Collapsed : Visibility.Visible;
        PhaseText.Visibility = StopButton.Visibility = working ? Visibility.Visible : Visibility.Collapsed;
        PhaseText.Text = T("Ekrana bakıyor", "Looking at the screen");
        SettingsPanel.Visibility = QuestionPanel.Visibility = Visibility.Collapsed;
        ShowHint();
        ShowFollowing();
        if (!working) ShowHeard("");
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
            PhaseText.Text = T("Seni bekliyor", "Waiting for you");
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

    public void Draw(Drawing drawing) => Dispatcher.BeginInvoke(() => _drawings.Draw(drawing));
    public void ClearDrawings() => Dispatcher.BeginInvoke(_drawings.Clear);

    private sealed class Back(Action undo) : IDisposable { public void Dispose() => undo(); }

    // ---- settings ----

    private void OpenSettings(string problem = "")
    {
        KeyLabel.Text = KeyStore.Load() is null ? T("OpenRouter anahtarı", "OpenRouter key") : T("OpenRouter anahtarı (kayıtlı; değiştirmek için yenisini yapıştır)", "OpenRouter key (saved; paste a new one to change it)");
        KeyBox.Clear();
        ModelBox.Text = _settings.Model;
        BudgetBox.Text = _settings.Budget.ToString("0.00", Culture);
        PicturesBox.IsChecked = _settings.KeepPictures;
        TurkishChoice.IsChecked = Texts.Language == Texts.Turkish;
        EnglishChoice.IsChecked = !TurkishChoice.IsChecked;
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
        if (key.Length > 0 && !KeyStore.LooksRight(key)) { ShowSettingsError(T("Bu bir OpenRouter anahtarına benzemiyor; sk-or- ile başlamalı.", "This does not look like an OpenRouter key; it should start with sk-or-.")); return; }
        if (!double.TryParse(BudgetBox.Text.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var budget) || budget is <= 0 or > 20)
        { ShowSettingsError(T("Dolar sınırı 0 ile 20 arasında bir sayı olmalı, örneğin 0,50.", "The dollar limit must be a number between 0 and 20, for example 0.50.")); return; }
        if (!ModelBox.Text.Contains('/')) { ShowSettingsError(T("Model adı anthropic/claude-haiku-5.5 biçiminde olmalı.", "The model name must look like anthropic/claude-haiku-5.5.")); return; }

        var shortcut = SkydiveShortcut.IsChecked == true ? AppSettings.SkydiveShortcut : AppSettings.OwnShortcut;
        if (!SetShortcut(shortcut))
        {
            SetShortcut(_settings.Shortcut);
            ShowSettingsError(T("Bu kısayolu şu an başka bir program kullanıyor. Skydive açıksa önce onu kapat ya da diğer kısayolu seç.", "Another program uses this shortcut right now. Close Skydive first if it is open, or choose the other shortcut."));
            return;
        }

        try
        {
            if (key.Length > 0) KeyStore.Save(key);
            _settings = _settings with { Model = ModelBox.Text.Trim(), Budget = budget, KeepPictures = PicturesBox.IsChecked == true, Shortcut = shortcut, Language = TurkishChoice.IsChecked == true ? Texts.Turkish : Texts.English };
            _settings.Save();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { ShowSettingsError(T("Kaydedilemedi: ", "Could not save: ") + error.Message); return; }
        KeyBox.Clear();
        Texts.Language = _settings.Language!;
        ShowTexts();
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

    private void OnSpeechLanguage(object sender, RoutedEventArgs e)
    {
        _settings = _settings with { Speech = Speech == SpeechModel.Turkish ? Texts.English : Texts.Turkish };
        ShowTexts();
        try { _settings.Save(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { ShowStatus(T("Kaydedilemedi: ", "Could not save: ") + error.Message, ""); }
    }

    private async void OnStart(object sender, RoutedEventArgs e) => await StartAsync();

    private async void OnGoalKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; await StartAsync(); }
        else if (_listening is null || Keyboard.Modifiers != ModifierKeys.None || e.Key is Key.LeftCtrl or Key.LeftAlt or Key.LeftShift or Key.RightCtrl or Key.RightShift or Key.System) return;
        else if (e.Key == Key.Escape) _listening.Cancel.Cancel();
        else StopListeningToEdit();
    }

    private void OnGoalClick(object sender, MouseButtonEventArgs e) { if (_listening is not null) StopListeningToEdit(); }

    private async void OnMic(object sender, RoutedEventArgs e) 
    {
        if (_running is not null) { SetFollowing(_following is null); return; }
        Goal.Focus();
        await ToggleListeningAsync();
    }

    private void OnGoalChanged(object sender, TextChangedEventArgs e) => ShowHint();

    private void ShowHint() => Hint.Visibility = Goal.Text.Length == 0 && Goal.Visibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;

    private void OnStop(object sender, RoutedEventArgs e) { PhaseText.Text = T("Duruyor", "Stopping"); _running?.Cancel(); }
    private void OnAllow(object sender, RoutedEventArgs e) => _question?.TrySetResult(true);
    private void OnRefuse(object sender, RoutedEventArgs e) => _question?.TrySetResult(false);
    private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnClose(object sender, RoutedEventArgs e) => Close();
    private void OnDrag(object sender, MouseButtonEventArgs e) { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); }
}
