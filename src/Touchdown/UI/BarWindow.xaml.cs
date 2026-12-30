using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Touchdown.ChatGPT;
using Touchdown.Errands;
using Touchdown.Speech;
using Touchdown.Watching;

namespace Touchdown.UI;

/// <summary>The bar at the top of the screen: takes the task, shows what is happening, asks for approval and shows the result.</summary>
public partial class BarWindow : Window, IUserSurface
{
    internal const double FullWidth = 400, MiniWidth = 138;
    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private static readonly Dictionary<string, Brush> DotBrushes = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Brush MiniPanelBrush = FrozenBrush(0xD8, 0x15, 0x17, 0x1B);
    private static readonly Brush MiniLineBrush = FrozenBrush(0x22, 0xFF, 0xFF, 0xFF);

    private static Brush FrozenBrush(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private readonly DispatcherTimer _updateTimer = new() { Interval = TimeSpan.FromHours(6) };
    private readonly DispatcherTimer _collapseTimer = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private readonly PointerRing _ring = new();
    private readonly DrawingLayer _drawings = new();
    private readonly SpeechCaption _caption = new();
    private readonly Stopwatch _clock = new();
    private AppSettings _settings = AppSettings.Load();
    private IntPtr _handle, _lastOther;
    private UserInput? _userInput;
    private CancellationTokenSource? _running;
    private TaskCompletionSource<bool>? _question;
    private Progress _progress = new(Phase.Thinking, 0, 0);
    private bool _closeWhenStopped, _working, _settingsOpen, _sessionActive, _micMuted, _closing;
    private bool _checkingUpdate, _installingUpdate, _updateDismissed;
    private bool _miniMode, _hoverExpanded;
    private string _latestStep = "";
    private TrayIcon? _tray;
    private AppUpdater.UpdateAvailable? _availableUpdate;
    private readonly VoiceInput _voice = new();
    private readonly ChatGPTSession _chatGpt = new(http: Http);
    private readonly SpendingGuard _spending = new();
    private readonly ErrandDesk _errands;
    private readonly WatchDesk _watcher;
    private Listening? _listening;
    private TaskRunner? _runner;
    private TaskHistory _session = new();
    private CancellationTokenSource? _following;
    private Task _followed = Task.CompletedTask;
    internal bool IsFollowing => _following is not null;
    internal bool IsMiniMode => _miniMode;
    internal SpeechCaption Caption => _caption;
    internal Action<string>? OnStandbyGoal;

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
        _errands = new ErrandDesk(name => new WebViewErrandWindow(name));
        _errands.Changed += state => Dispatcher.BeginInvoke(() => OnErrandChanged(state));
        _errands.Completed += state => Dispatcher.BeginInvoke(() => OnErrandCompleted(state));
        _watcher = new WatchDesk(
            hwnd => WindowCapture.Capture(hwnd),
            JudgeWatchAsync,
            () => _running is not null,
            hwnd => WindowCapture.CloseWindow(hwnd));
        _watcher.Alerted += alert => Dispatcher.BeginInvoke(() => OnWatchAlert(alert));
        _watcher.Changed += () => Dispatcher.BeginInvoke(UpdateMenuActionTexts);
        ShowTexts();
        SourceInitialized += (_, _) => Prepare();
        Loaded += (_, _) =>
        {
            Left = SystemParameters.WorkArea.Left + (SystemParameters.WorkArea.Width - ActualWidth) / 2;
            Top = SystemParameters.WorkArea.Top + 6;
            Goal.Focus();
            if (System.Windows.Application.Current is not null && !_settings.SetupDone && (!HasActiveProviderAuth() || !Speech.IsInstalled))
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, OpenSetupWizard);
        };
        Closing += (_, e) =>
        {
            _closing = true;
            _listening?.Cancel.Cancel();
            // Let the task release the mouse and write its log before the program ends.
            if (_running is not null)
            {
                e.Cancel = _closeWhenStopped = true;
                _running.Cancel();
                return;
            }
            if (_following is not null)
            {
                e.Cancel = true;
                SetFollowing(false);
                _ = CloseAfterFollowingAsync();
            }
        };
        Closed += (_, _) =>
        {
            _collapseTimer.Stop();
            _updateTimer.Stop();
            if (_handle != IntPtr.Zero) Native.UnregisterHotKey(_handle, 1);
            _userInput?.Dispose();
            _tray?.Dispose();
            _errands.Dispose();
            _watcher.Dispose();
            _ring.Close();
            _drawings.Close();
            _caption.Close();
            _voice.Dispose();
        };
        _tick.Tick += (_, _) => Tick();
        _updateTimer.Tick += (_, _) => _ = CheckForUpdatesAsync(manual: false);
        _collapseTimer.Tick += (_, _) =>
        {
            _collapseTimer.Stop();
            if (_working && !IsMouseOver && MenuButton.ContextMenu?.IsOpen != true) SetHoverExpanded(false);
        };
        MenuButton.ContextMenu!.Closed += (_, _) =>
        {
            if (_working && _hoverExpanded && !IsMouseOver) _collapseTimer.Start();
        };
    }

    internal void ShowTexts()
    {
        Label(MenuButton, T("Menü", "Menu"));
        SettingsItem.Header = T("Ayarlar", "Settings");
        SetupItem.Header = T("Kurulum sihirbazı", "Setup wizard");
        UpdateMenuActionTexts();
        MinimizeItem.Header = T("Küçült", "Minimize");
        CloseItem.Header = T("Kapat", "Close");
        ShowUpdateTexts();
        SpeechButton.Content = Speech.Language.ToUpperInvariant();
        Label(SpeechButton, Speech == SpeechModel.Turkish ? T("Türkçe dinliyorum; İngilizce için tıkla", "I listen in Turkish; click for English") : T("İngilizce dinliyorum; Türkçe için tıkla", "I listen in English; click for Turkish"));
        System.Windows.Automation.AutomationProperties.SetName(Goal, T("Yapılacak iş", "Task"));
        StopButton.Content = T("Durdur", "Stop");
        SteerHint.Text = T("Yön ver veya soru sor…", "Give a direction or ask…");
        Label(SteerButton, T("Yazarak yön ver", "Type a direction"));
        System.Windows.Automation.AutomationProperties.SetName(Steer, T("Çalışırken yön ver", "Give a direction while it works"));
        StopButton.ToolTip = T("Esc'ye iki kez basmak da durdurur", "Pressing Esc twice also stops");
        MiniStopButton.ToolTip = StopButton.ToolTip;
        System.Windows.Automation.AutomationProperties.SetName(MiniStopButton, T("Durdur", "Stop"));
        Hint.Text = IdleHint;
        RefuseButton.Content = T("Yapma", "Don't");
        AllowButton.Content = T("İzin ver  ·  Tab", "Allow  ·  Tab");
        ShowButtons();
    }

    private static void Label(FrameworkElement part, string text)
    {
        System.Windows.Automation.AutomationProperties.SetName(part, text);
        part.ToolTip = text;
    }

    private async Task CloseAfterFollowingAsync()
    {
        await _followed;
        Close();
    }

    /// <summary>The main button does the next sensible thing: speak, finish speaking, or start what is written.</summary>
    private void ShowButtons()
    {
        bool listening = _listening is not null, following = _following is not null, empty = Goal.Text.Trim().Length == 0;
        Label(StartButton, StartText.Text = listening ? T("Bitir", "Finish") : empty ? T("Konuş", "Speak") : T("Başlat", "Start"));
        StartButton.Visibility = _working || (following && !listening && empty) ? Visibility.Collapsed : Visibility.Visible;
        StartIcon.Visibility = !listening && empty ? Visibility.Visible : Visibility.Collapsed;
        MicButton.Visibility = _working || following || (_sessionActive && Speech.IsInstalled) || (!listening && !empty) ? Visibility.Visible : Visibility.Collapsed;
        Wave.Visibility = listening ? Visibility.Visible : Visibility.Collapsed;
        SpeechButton.Visibility = _working || listening ? Visibility.Collapsed : Visibility.Visible;
        Hint.Text = listening ? ListeningHint : following ? StandbyHint : IdleHint;
        Hint.Visibility = !_working && Goal.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string IdleHint => T("Ne yapayım?", "What should I do?");
    private static string ListeningHint => T("Dinliyorum…", "Listening…");
    private static string StandbyHint => T("Dinliyorum — konuş veya yaz…", "Listening — speak or type…");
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
        _userInput = new UserInput(ClearDrawings, () => Dispatcher.BeginInvoke(() => _running?.Cancel()), () => Dispatcher.BeginInvoke(OnUserTouch), ApproveByKey);
        _ring.Show();
        _tick.Start();
        if (System.Windows.Application.Current is not null)
        {
            _tray = new TrayIcon(
                () => Dispatcher.BeginInvoke(Open),
                () => Dispatcher.BeginInvoke(ToggleVisible),
                () => Dispatcher.BeginInvoke(() => OnUpdateMenu(this, new RoutedEventArgs())),
                () => Dispatcher.BeginInvoke(() => { if (!_working) OnSettings(this, new RoutedEventArgs()); }),
                () => Dispatcher.BeginInvoke(Close));
            _tray.UpdateTexts(_availableUpdate?.Version);
            _updateTimer.Start();
            _ = CheckUpdatesSoonAsync();
        }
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
        if (_settingsOpen) return;
        if (_running is not null) { WindowState = WindowState == WindowState.Minimized ? WindowState.Normal : WindowState.Minimized; return; }
        Open();
        if (_following is not null) return;
        await ToggleListeningAsync();
    }

    private bool SetShortcut(string shortcut)
    {
        Native.UnregisterHotKey(_handle, 1);
        uint second = shortcut == AppSettings.SkydiveShortcut ? 0x4u : 0x1u; // Shift or Alt, beside Ctrl
        return Native.RegisterHotKey(_handle, 1, 0x2 | second | 0x4000, 0x20);
    }

    /// <summary>Gets speech ready before the user asks for it.</summary>
    internal void PrepareSpeech() => _voice.Prepare(Speech);

    public void Open()
    {
        if (!IsVisible) Show();
        WindowState = WindowState.Normal;
        EnsureOnScreen();
        if (_running is not null) return;
        Activate();
        Goal.Focus();
    }

    internal void EnsureOnScreen()
    {
        double width = ActualWidth > 0 ? ActualWidth : (double.IsNaN(Width) ? FullWidth : Width);
        double height = ActualHeight > 0 ? ActualHeight : 44;
        var dpi = VisualTreeHelper.GetDpi(this);
        var centerPx = new System.Drawing.Point((int)Math.Round((Left + width / 2) * dpi.DpiScaleX), (int)Math.Round((Top + height / 2) * dpi.DpiScaleY));
        var screens = System.Windows.Forms.Screen.AllScreens;
        if (screens.Any(s => s.WorkingArea.Contains(centerPx))) return;
        var primary = System.Windows.Forms.Screen.PrimaryScreen!.WorkingArea;
        Left = primary.Left / dpi.DpiScaleX + Math.Max(6, (primary.Width / dpi.DpiScaleX - width) / 2);
        Top = primary.Top / dpi.DpiScaleY + 6;
    }

    private void ToggleVisible()
    {
        if (!IsVisible || WindowState == WindowState.Minimized) Open();
        else WindowState = WindowState.Minimized;
    }

    private void Tick()
    {
        var front = Native.GetForegroundWindow();
        if (front != IntPtr.Zero && !Native.IsOwnWindow(front) && Native.WindowTitle(front).Length > 0) _lastOther = front;
        if (_running is not null) ShowFacts();
        if (Steer.IsKeyboardFocused) HoldWhileSteering();
    }

    // ---- speaking ----

    private async Task ToggleListeningAsync()
    {
        if (_listening is not null) { _listening.Done.Cancel(); return; }
        if (_running is not null) return;
        if (!HasActiveProviderAuth()) { OpenSettings(AuthMissingMessage); return; }

        var round = _listening = new Listening();
        var model = Speech;
        var before = Goal.Text.Trim();
        string Whole(string said) => before.Length == 0 ? said : $"{before} {said}".Trim();
        string said = "";
        ShowListening(true);
        try
        {
            if (!model.IsInstalled || !await model.IsHealthyAsync(round.Cancel.Token))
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
                Wave.Add(level);
            }), round.Done.Token, round.Cancel.Token);
            Goal.Text = Whole(said);
            Goal.CaretIndex = Goal.Text.Length;
            Motion.Reveal(StatusPanel, false);
            if (said.Length == 0) ShowStatus(T("Bir şey duymadım. Mikrofonun açık olduğunu kontrol edip yeniden dene.", "I did not hear anything. Check that the microphone is on and try again."), "");
        }
        catch (OperationCanceledException) { Goal.Text = before; Motion.Reveal(StatusPanel, false); }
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
        Hint.Text = on ? ListeningHint : IdleHint;
        Wave.Clear();
        ShowButtons();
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
        Label(MicButton, on ? T("Dinliyorum; kapatmak için tıkla", "Listening; click to turn off")
            : !Speech.IsInstalled && _working ? T("Sesle yön vermek için tıkla (68 MB model bir kez iner)", "Click to steer by voice (downloads 68 MB model once)")
            : _working ? T("Çalışırken beni dinle", "Listen while working")
            : T("Beni dinle", "Listen to me"));
        ShowHeard("");
        UpdateMiniVisuals();
        if (!_working)
        {
            ShowButtons();
            if (on) SetDot("#F2B84B", true);
        }
    }

    private void ShowHeard(string text, SpeechCaption.CaptionKind kind = SpeechCaption.CaptionKind.Live, bool persist = false)
    {
        if (string.IsNullOrWhiteSpace(text)) _caption.HideNow();
        else _caption.ShowText(text, _handle, kind, persist);
    }

    private async Task FollowAsync(Task before, CancellationToken stop)
    {
        await before;
        try
        {
            var model = Speech;
            if (!model.IsInstalled || !await model.IsHealthyAsync(stop))
                await model.InstallAsync(Http,
                    mb => Dispatcher.BeginInvoke(() => { if (!stop.IsCancellationRequested) ShowHeard(T($"Ses modeli iniyor… {mb:0} / 68 MB", $"Downloading speech model… {mb:0} / 68 MB"), SpeechCaption.CaptionKind.Live, persist: true); }),
                    stop);
            await _voice.FollowAsync(model,
                text => Dispatcher.BeginInvoke(() => { if (!stop.IsCancellationRequested) Heard(text); }),
                stop,
                partial: text => Dispatcher.BeginInvoke(() => { if (!stop.IsCancellationRequested && _listening is null) ShowHeard($"“{text}…”", SpeechCaption.CaptionKind.Live); }));
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (!stop.IsCancellationRequested)
        {
            // The task goes on without the microphone.
            SetFollowing(false);
            if (_working) ShowHeard(T("Dinleyemedim: ", "Could not listen: ") + error.Message, SpeechCaption.CaptionKind.Error);
            else ShowStatus(T("Dinleyemedim: ", "Could not listen: ") + error.Message, "");
        }
        catch (Exception) { }
    }

    private long _handsOffUntil;

    /// <summary>After pressing a button of the bar the hand is still on the mouse; that is not taking over.</summary>
    private void ExpectHand() => _handsOffUntil = Environment.TickCount64 + 1500;

    internal void OnUserTouch()
    {
        if (!_settings.PauseOnTouch) return;
        // While a question is open the user has to use the mouse; moving or closing a bubble is not taking over either.
        if (_question is null && !_drawings.IsPointed && Environment.TickCount64 >= _handsOffUntil) _runner?.Touched();
    }

    internal void Heard(string text)
    {
        if (_settingsOpen || _closing) return;
        if (_running is not null)
        {
            if (SpokenWords.IsStop(text)) { ShowHeard($"“{text}”", SpeechCaption.CaptionKind.Final); _running.Cancel(); }
            else if (_question is not null && SpokenWords.IsRefusal(text)) _question.TrySetResult(false);
            else if (_question is not null && SpokenWords.IsApproval(text)) ApproveByKey();
            else if (SpokenWords.IsInstruction(text) || SpokenWords.IsSteering(text)) { ShowHeard($"“{text}”", SpeechCaption.CaptionKind.Final); _runner?.Tell(text); }
            else ShowHeard("");
            return;
        }
        if (_listening is not null || SpokenWords.IsStop(text) || !SpokenWords.IsInstruction(text) || Goal.Text.Trim().Length > 0) return;
        Goal.Text = text;
        if (OnStandbyGoal is not null) OnStandbyGoal(text);
        else _ = StartAsync(spoken: true);
    }

    // ---- typing while a task runs ----

    /// <summary>How long the task waits for the next key in the field. Afterwards it goes on, so a forgotten cursor never stops it.</summary>
    private const int WritingPause = 30_000, EmptyPause = 5_000;

    /// <summary>The PC has one keyboard, so the agent rests while the user writes to it.</summary>
    private void HoldWhileSteering()
    {
        if (Native.IdleTime() < (Steer.Text.Length > 0 ? WritingPause : EmptyPause)) _runner?.Touched();
        else LeaveSteering();
    }

    private void OnSteerClick(object sender, MouseButtonEventArgs e)
    {
        Native.SetExtendedStyle(_handle, Native.NoActivate, false);
        Activate();
        Steer.Focus();
    }

    private void LeaveSteering()
    {
        Keyboard.ClearFocus();
        Native.SetExtendedStyle(_handle, Native.NoActivate, _working);
        if (_lastOther != IntPtr.Zero) Native.SetForegroundWindow(_lastOther);
    }

    private void OnSteerToggle(object sender, RoutedEventArgs e)
    {
        if (SteerPanel.Visibility == Visibility.Visible)
        {
            SteerPanel.Visibility = Visibility.Collapsed;
            LeaveSteering();
            UpdateMiniMode();
            return;
        }
        _collapseTimer.Stop();
        SteerPanel.Visibility = Visibility.Visible;
        UpdateMiniMode();
        Native.SetExtendedStyle(_handle, Native.NoActivate, false);
        Activate();
        Steer.Focus();
    }

    private void OnSteerKey(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape)) return;
        e.Handled = true;
        var words = e.Key == Key.Enter ? Steer.Text.Trim() : "";
        Steer.Clear();
        SteerPanel.Visibility = Visibility.Collapsed;
        LeaveSteering();
        UpdateMiniMode();
        if (words.Length == 0) return;
        ShowHeard($"“{words}”", SpeechCaption.CaptionKind.Final);
        if (SpokenWords.IsStop(words)) _running?.Cancel();
        else _runner?.Tell(words, typed: true);
    }

    private void OnSteerChanged(object sender, TextChangedEventArgs e) => SteerHint.Visibility = Steer.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

    // ---- running a task ----

    /// <summary>Asked when a limit is reached. The task waits instead of being lost halfway.</summary>
    private Task<bool> AskToGoOnAsync(string reached, CancellationToken ct) =>
        AskAsync(reached + "\n" + T("İzin verirsen aynı sınır kadar daha sürer.", "If you allow it, it goes on for the same amount again."), ct);

    private void UpdateMenuActionTexts()
    {
        WatchItem.Header = _watcher.Active.Count > 0
            ? T($"İzlemeyi durdur ({_watcher.Active.Count})", $"Stop watching ({_watcher.Active.Count})")
            : T("Aktif pencereyi izle…", "Watch active window…");
        ErrandItem.Header = _errands.Active.Count > 0
            ? T($"Arka plan işlerini durdur ({_errands.Active.Count})", $"Stop background tasks ({_errands.Active.Count})")
            : T("Arka planda görev başlat…", "Start background task…");
    }

    private bool HasActiveProviderAuth() =>
        _settings.Provider == AppSettings.ChatGptProvider ? _chatGpt.IsSignedIn : KeyStore.Load() is not null;

    private string AuthMissingMessage =>
        _settings.Provider == AppSettings.ChatGptProvider
            ? T("Önce Ayarlar'dan ChatGPT hesabına giriş yap.", "Sign in to your ChatGPT account in Settings first.")
            : KeyFirst;

    private IModel CreateModel(string? openRouterKey) =>
        _settings.Provider == AppSettings.ChatGptProvider
            ? new ChatGPTPlanModel(_chatGpt, Http)
            : new OpenRouterModel(Http, openRouterKey!, _settings.Model);

    private async Task<(string Text, double Cost)> AskAuxJsonAsync(string systemPrompt, string userPrompt, byte[]? jpeg, CancellationToken ct)
    {
        if (_settings.Provider == AppSettings.ChatGptProvider)
        {
            var chatModel = new ChatGPTPlanModel(_chatGpt, Http);
            var (text, cost) = await chatModel.AskJsonAsync(systemPrompt, userPrompt, ct);
            return (text, cost);
        }
        var key = KeyStore.Load() ?? throw new ModelException(KeyFirst);
        var orModel = new OpenRouterModel(Http, key, _settings.Model);
        var res = await orModel.AskJsonAsync(systemPrompt, userPrompt, jpeg, ct);
        _spending.Record(res.Cost);
        return res;
    }

    private async Task<(bool Matched, string Summary, double Cost)> JudgeWatchAsync(WatchOrder order, byte[] jpeg, CancellationToken ct)
    {
        const string system = """
            You watch a Windows app window for the user. Look at the screenshot and decide if the CONDITION is now met.
            Reply ONLY with raw JSON: {"matched": true|false, "summary": "one short sentence"}.
            """;
        var prompt = $"WINDOW: {PrivacyRedactor.Redact(order.WindowTitle)} ({order.ProcessName})\nCONDITION: {order.Condition}";
        var (text, cost) = await AskAuxJsonAsync(system, prompt, jpeg, ct);
        try
        {
            using var doc = PlanReader.RepairAndParse(text);
            bool matched = doc.RootElement.TryGetProperty("matched", out var m) && m.ValueKind == System.Text.Json.JsonValueKind.True;
            var summary = doc.RootElement.TryGetProperty("summary", out var s) && s.ValueKind == System.Text.Json.JsonValueKind.String ? s.GetString()! : order.Condition;
            return (matched, summary, cost);
        }
        catch (System.Text.Json.JsonException)
        {
            return (false, T("Görüntü yorumlanamadı.", "Could not interpret the snapshot."), cost);
        }
    }

    private static string? StripPrefix(string text, params string[] prefixes)
    {
        foreach (var prefix in prefixes)
            if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return text[prefix.Length..].Trim();
        return null;
    }

    private void OnWatchMenu(object sender, RoutedEventArgs e)
    {
        if (_watcher.Active.Count > 0)
        {
            _watcher.CancelAll();
            ShowStatus(T("Pencere izleme durduruldu.", "Window watching stopped."), "");
            return;
        }
        Open();
        if (Goal.Text.Trim().Length == 0)
            Goal.Text = T("izle: ", "watch: ");
        Goal.CaretIndex = Goal.Text.Length;
        Goal.Focus();
    }

    private void OnErrandMenu(object sender, RoutedEventArgs e)
    {
        if (_errands.Active.Count > 0)
        {
            _errands.StopAll();
            UpdateMenuActionTexts();
            ShowStatus(T("Arka plan görevleri durduruldu.", "Background tasks stopped."), "");
            return;
        }
        Open();
        if (Goal.Text.Trim().Length == 0)
            Goal.Text = T("arka planda ", "in the background ");
        Goal.CaretIndex = Goal.Text.Length;
        Goal.Focus();
    }

    private void StartBackgroundErrand(string errandGoal)
    {
        if (!HasActiveProviderAuth()) { OpenSettings(AuthMissingMessage); return; }
        var (started, _, msg) = _errands.Start(
            name: null,
            goal: errandGoal,
            initialUrl: null,
            askModel: async (sys, usr, ct) => (await AskAuxJsonAsync(sys, usr, null, ct)).Text,
            askUser: (state, desc, ct) => AskAsync($"{state.Name}\n{desc}", ct));
        UpdateMenuActionTexts();
        ShowStatus(started ? T($"Arka plan görevi başlatıldı: {errandGoal}", $"Background task started: {errandGoal}") : msg, "");
        if (started) Goal.Clear();
    }

    private void StartWindowWatch(string condition)
    {
        if (!HasActiveProviderAuth()) { OpenSettings(AuthMissingMessage); return; }
        var hwnd = _lastOther;
        if (hwnd == IntPtr.Zero || !WindowCapture.IsAlive(hwnd))
        {
            ShowStatus(T("İzlenecek açık bir pencere bulunamadı. Önce o pencereye tıkla.", "No open window found to watch. Click that window first."), "");
            return;
        }
        var order = new WatchOrder(
            Guid.NewGuid(),
            hwnd,
            Native.WindowTitle(hwnd),
            Native.ProcessName(hwnd),
            condition,
            CloseOnMatch: false,
            MaxCostUsd: Math.Max(0.05, Math.Min(0.50, _settings.Budget)),
            DateTimeOffset.UtcNow);
        if (_watcher.TryStart(order, out var err))
        {
            ShowStatus(T($"İzleniyor: {order.WindowTitle} — {condition}", $"Watching: {order.WindowTitle} — {condition}"), "");
            Goal.Clear();
        }
        else ShowStatus(err, "");
    }

    private void OnErrandChanged(ErrandState state)
    {
        UpdateMenuActionTexts();
        if (_running is null && state.Status == ErrandStatus.WaitingApproval)
            ShowStatus($"{state.Name}: {state.LastNote}", "");
    }

    private void OnErrandCompleted(ErrandState state)
    {
        UpdateMenuActionTexts();
        System.Media.SystemSounds.Asterisk.Play();
        if (_running is null)
            ShowStatus($"{state.Name}: {state.Result ?? state.LastNote}", "");
        else
            ShowHeard($"{state.Name}: {state.Result ?? state.LastNote}", SpeechCaption.CaptionKind.Final);
    }

    private void OnWatchAlert(WatchAlert alert)
    {
        UpdateMenuActionTexts();
        System.Media.SystemSounds.Asterisk.Play();
        var text = $"{alert.Order.WindowTitle}: {alert.Summary}";
        if (_running is null) ShowStatus(text, "");
        else ShowHeard(text, SpeechCaption.CaptionKind.Final);
    }

    private async Task StartAsync(bool spoken = false)
    {
        if (_listening is not null) { _listening.Done.Cancel(); return; }
        var goal = Goal.Text.Trim();
        if (goal.Length == 0 || _running is not null) return;
        if (StripPrefix(goal, "arka planda ", "arkaplanda ", "in the background ", "background: ") is { Length: > 0 } errandGoal)
        {
            StartBackgroundErrand(errandGoal);
            return;
        }
        if (StripPrefix(goal, "izle: ", "pencereyi izle: ", "watch: ", "watch window: ") is { Length: > 0 } watchCondition)
        {
            StartWindowWatch(watchCondition);
            return;
        }
        if (!HasActiveProviderAuth()) { OpenSettings(AuthMissingMessage); return; }
        var key = _settings.Provider == AppSettings.OpenRouterProvider ? KeyStore.Load() : null;

        var stop = _running = new CancellationTokenSource();
        var log = new FileRunLog(_settings.KeepPictures);
        _sessionActive = true;
        if (spoken) _micMuted = false;
        _progress = new(Phase.Thinking, 0, 0);
        _clock.Restart();
        _drawings.Clear();
        _drawings.BeginTurn();
        ShowWorking(true, goal);
        if (_lastOther != IntPtr.Zero) Native.SetForegroundWindow(_lastOther);
        Ending? lastEnding = null;

        try
        {
            if (_lastOther != IntPtr.Zero) await Task.Delay(150);
            using var desktop = new WindowsDesktop(this, _settings.Speed, _settings.Monitor, _settings.FastCapture, _settings.PrivacyShield, _settings.BorrowPointer);
            bool useChatGpt = _settings.Provider == AppSettings.ChatGptProvider;
            var runner = new TaskRunner(CreateModel(key), desktop, log,
                new Limits(Dollars: _settings.Budget), p => Dispatcher.BeginInvoke(() => ShowProgress(p)))
                {
                    QuickSteps = !useChatGpt && _settings.QuickSteps && OpenRouterModel.CanSkipThinking(_settings.Model),
                    StreamActions = _settings.StreamActions,
                    Spending = useChatGpt ? null : _spending,
                    DailyLimit = useChatGpt ? 0 : _settings.DailyBudget,
                    Instructions = _settings.Instructions,
                    Memory = _settings.Memory ? new TaskMemory(TaskMemory.DefaultFile) : null,
                    History = _session,
                    AskToGoOn = AskToGoOnAsync,
                    OnStreamText = text => Dispatcher.BeginInvoke(() => ShowStreamText(text))
                };
            _runner = runner;
            ExpectHand();
            // Typed tasks are listened to as well, but a speech model is never downloaded unasked.
            if (Speech.IsInstalled && !_micMuted) SetFollowing(true);
            var result = await Task.Run(() => runner.RunAsync(spoken ? goal + TaskRunner.SpokenNote : goal, stop.Token));
            lastEnding = result.Ending;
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
            if (_closeWhenStopped)
            {
                SetFollowing(false);
                await _followed; // the microphone must be closed before the program may end
            }
            _runner = null;
            _running = null;
            ShowButtons();
            ShowFollowing();
            stop.Dispose();
            if (lastEnding != Ending.Replied) System.Media.SystemSounds.Asterisk.Play();
            if (_closeWhenStopped) Close();
        }
    }

    private void ShowStreamText(string text)
    {
        if (_running is null || string.IsNullOrEmpty(text)) return;
        var shown = text.Length > 1500 ? text[..1500] + "…" : text;
        if (Native.GetWindowRect(_handle, out var bar))
            _drawings.Stream(shown, (bar.Left + bar.Right) / 2.0, bar.Bottom);
    }

    internal void ShowProgress(Progress progress)
    {
        if (_running is null) return;
        _progress = progress;
        ShowPaused(progress.Phase == Phase.Paused);
        AddStep(progress.Text);
        ShowFacts();
    }

    internal void ShowPaused(bool paused)
    {
        if (paused) _clock.Stop(); else _clock.Start();
        SetDot(paused ? "#A9A69E" : "#F2B84B", !paused);
        UpdateMiniVisuals();
    }

    /// <summary>Shows only the latest step in one compact line so the bar stays slim.</summary>
    internal void AddStep(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || (Steps.Children.Count > 0 && ((TextBlock)Steps.Children[^1]).Text == text)) return;
        _latestStep = text;
        Steps.Children.Clear();
        Steps.Children.Add(new TextBlock { Text = text, ToolTip = text, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 1, 0, 1), Foreground = (Brush)FindResource("Quiet") });
        Motion.Reveal(StepsPanel, true);
        UpdateMiniVisuals();
    }

    private string PhaseName =>
        _running is { IsCancellationRequested: true } ? T("Duruyor", "Stopping")
        : _question is not null ? T("Seni bekliyor", "Waiting for you")
        : _progress.Turn == 0 ? T("Ekrana bakıyor", "Looking at the screen")
        : _progress.Phase switch
        {
            Phase.Thinking => T("Düşünüyor", "Thinking"),
            Phase.Acting => T("Yapıyor", "Working"),
            Phase.Paused => T("Kontrol sende, bırakınca sürer", "You are in control, goes on when you let go"),
            Phase.Waiting => T("Ekranı bekliyor", "Waiting for the screen"),
            _ => T("Kontrol ediyor", "Checking")
        };

    private void ShowFacts()
    {
        Facts.Text = $"{PhaseName}  ·  {FactLine(_progress.Turn, _clock.Elapsed, _progress.Cost)}";
        UpdateMiniVisuals();
    }

    private static string FactLine(int turn, TimeSpan time, double cost) =>
        T(string.Create(Culture, $"{turn}. adım  ·  {(int)time.TotalMinutes}:{time.Seconds:00}  ·  {cost:0.000} dolar"),
          string.Create(Culture, $"Step {turn}  ·  {(int)time.TotalMinutes}:{time.Seconds:00}  ·  ${cost:0.000}"));

    internal void ShowResult(RunResult result)
    {
        var (title, color) = result.Ending switch
        {
            Ending.Finished => (T("Bitti", "Done"), "#7CCB8B"),
            Ending.Replied => (T("Yanıt", "Reply"), _following is not null ? "#F2B84B" : "#7CCB8B"),
            Ending.NeedsUser => (T("Seni bekliyor", "Waiting for you"), "#F2B84B"),
            Ending.Unconfirmed => (T("Tamamlanamadı", "Not completed"), "#FF7A63"),
            Ending.LimitReached => (T("Sınıra geldi", "Limit reached"), "#F2B84B"),
            Ending.Stopped => (T("Durduruldu", "Stopped"), "#A9A69E"),
            _ => (T("Hata", "Error"), "#FF7A63")
        };
        var facts = FactLine(result.Turns, result.Duration, result.Cost);
        ShowEnd(title, result.Message, color, facts);
        if (result.Ending is not (Ending.Finished or Ending.Replied or Ending.Stopped)) return;
        // Good news needs no place in the bar: it hangs below it as a bubble for a while and stays in the logo's tooltip.
        Motion.Reveal(StatusPanel, false);
        Dot.ToolTip = $"{result.Message}\n{facts}";
        if (result.Ending is (Ending.Finished or Ending.Replied) && result.Message.Length > 0 && Native.GetWindowRect(_handle, out var bar))
        {
            var text = result.Message.Length > 1500 ? result.Message[..1500] + "…" : result.Message;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                if (_running is null && Native.GetWindowRect(_handle, out bar))
                {
                    if (_drawings.HasStream) _drawings.FinishStream(text, (bar.Left + bar.Right) / 2.0, bar.Bottom);
                    else if (!_drawings.IsVisible) _drawings.Draw(new Drawing("bubble", (bar.Left + bar.Right) / 2.0, bar.Bottom, 0, 0, text));
                }
            });
        }
    }

    private void ShowEnd(string title, string message, string color, string facts)
    {
        ShowWorking(false);
        ShowStatus($"{title}: {message}", facts);
        SetDot(color, false);
        // Words that were not sent in time are not lost.
        Goal.Text = Steer.Text;
        Steer.Clear();
    }

    internal void ShowWorking(bool working, string goal = "")
    {
        _working = working;
        _hoverExpanded = false;
        _collapseTimer.Stop();
        _latestStep = "";
        // While working the bar never takes the keyboard, so typed text goes to the program in front.
        Native.SetExtendedStyle(_handle, Native.NoActivate, working);
        Goal.Visibility = StartButton.Visibility = working ? Visibility.Collapsed : Visibility.Visible;
        WorkText.Visibility = StopButton.Visibility = SteerButton.Visibility = working ? Visibility.Visible : Visibility.Collapsed;
        SteerPanel.Visibility = Visibility.Collapsed;
        SettingsItem.IsEnabled = SetupItem.IsEnabled = !working;
        _tray?.SetWorking(working);
        TitleText.Text = string.Join(' ', goal.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        TitleText.ToolTip = goal;
        if (working) { Steps.Children.Clear(); ShowFacts(); }
        Motion.Reveal(StatusPanel, false);
        Motion.Reveal(QuestionPanel, false);
        Motion.Reveal(StepsPanel, false);
        UpdatePanel.Visibility = !working && _availableUpdate is not null && !_updateDismissed ? Visibility.Visible : Visibility.Collapsed;
        ShowButtons();
        ShowFollowing();
        if (!working) { ShowHeard(""); _ring.HideCursor(); }
        SetDot("#F2B84B", working);
        UpdateMiniMode();
    }

    internal void SetHoverExpanded(bool expanded)
    {
        _hoverExpanded = expanded;
        UpdateMiniMode();
    }

    private bool ShouldBeMini() =>
        _working && !_hoverExpanded && _question is null && SteerPanel.Visibility != Visibility.Visible && MenuButton.ContextMenu?.IsOpen != true;

    private void UpdateMiniMode()
    {
        bool mini = ShouldBeMini();
        if (mini != _miniMode)
        {
            _miniMode = mini;
            MiniRow.Visibility = mini ? Visibility.Visible : Visibility.Collapsed;
            FullContent.Visibility = mini ? Visibility.Collapsed : Visibility.Visible;
            RootBorder.Padding = mini ? new Thickness(5, 3, 4, 3) : new Thickness(12, 6, 8, 6);
            RootBorder.CornerRadius = mini ? new CornerRadius(13) : new CornerRadius(18);
            RootBorder.Background = mini ? MiniPanelBrush : (Brush)FindResource("Panel");
            RootBorder.BorderBrush = mini ? MiniLineBrush : (Brush)FindResource("Line");

            double oldWidth = double.IsNaN(Width) ? FullWidth : Width;
            double targetWidth = mini ? MiniWidth : FullWidth;
            double center = Left + oldWidth / 2;
            Width = targetWidth;
            if (IsLoaded && !double.IsNaN(Left))
            {
                double nextLeft = center - targetWidth / 2;
                if (_handle != IntPtr.Zero)
                {
                    var work = System.Windows.Forms.Screen.FromHandle(_handle).WorkingArea;
                    var dpi = VisualTreeHelper.GetDpi(this);
                    double minX = work.Left / dpi.DpiScaleX + 6;
                    double maxX = Math.Max(minX, work.Right / dpi.DpiScaleX - targetWidth - 6);
                    nextLeft = Math.Clamp(nextLeft, minX, maxX);
                }
                Left = nextLeft;
            }
        }
        UpdateMiniVisuals();
    }

    private void UpdateMiniVisuals()
    {
        bool paused = _progress.Phase == Phase.Paused;
        bool stopping = _running is { IsCancellationRequested: true };
        MiniText.Text = stopping || paused ? PhaseName
            : _latestStep.Length > 0 ? _latestStep
            : TitleText.Text.Length > 0 ? TitleText.Text
            : PhaseName;

        var tipParts = new List<string>(3);
        if (TitleText.Text.Length > 0) tipParts.Add(TitleText.Text);
        if (Facts.Text.Length > 0) tipParts.Add(Facts.Text);
        if (_latestStep.Length > 0 && _latestStep != TitleText.Text) tipParts.Add(_latestStep);
        MiniRow.ToolTip = tipParts.Count > 0 ? string.Join('\n', tipParts) : null;

        MiniMicRing.Visibility = _following is not null ? Visibility.Visible : Visibility.Collapsed;
        MiniOrbCore.Fill = paused ? (Brush)FindResource("Quiet") : (Brush)FindResource("Amber");
        bool pulse = _miniMode && _working && !paused && SystemParameters.ClientAreaAnimation;
        MiniOrbHalo.BeginAnimation(OpacityProperty, pulse
            ? new DoubleAnimation(0.95, 0.25, TimeSpan.FromMilliseconds(750)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever }
            : null);
        if (!pulse) MiniOrbHalo.Opacity = paused ? 0.25 : 0.8;
    }

    private void OnBarMouseEnter(object sender, MouseEventArgs e)
    {
        _collapseTimer.Stop();
        if (_working && _miniMode) SetHoverExpanded(true);
    }

    private void OnBarMouseLeave(object sender, MouseEventArgs e)
    {
        if (_working && _hoverExpanded) _collapseTimer.Start();
    }

    private void ShowStatus(string text, string facts)
    {
        StatusText.Text = text;
        Note.Text = facts;
        Note.Visibility = facts.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Motion.Reveal(StatusPanel, true);
    }

    private void SetDot(string color, bool pulsing)
    {
        if (!DotBrushes.TryGetValue(color, out var brush))
        {
            brush = (Brush)new BrushConverter().ConvertFromString(color)!;
            if (brush.CanFreeze) brush.Freeze();
            DotBrushes[color] = brush;
        }
        Dot.Fill = brush;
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
            _askedAt = Environment.TickCount64;
            _question = answer;
            WindowState = WindowState.Normal;
            // The first line is the question, the rest explains it.
            var lines = question.Split('\n', 2);
            QuestionTitle.Text = lines[0];
            QuestionText.Text = lines.Length > 1 ? lines[1] : "";
            UpdateMiniMode();
            Motion.Reveal(QuestionPanel, true);
            ShowFacts();
            System.Media.SystemSounds.Exclamation.Play();
        });
        try { return await answer.Task.WaitAsync(ct); }
        finally { await Dispatcher.InvokeAsync(() => { _question = null; ExpectHand(); Motion.Reveal(QuestionPanel, false); UpdateMiniMode(); }); }
    }

    /// <summary>A Tab pressed while typing elsewhere must not approve a question that has only just appeared.</summary>
    internal const int TimeToRead = 1000;
    private long _askedAt;

    /// <summary>Tab or a spoken yes allows the open question. Called from the keyboard thread; the agent's own keys never get here.</summary>
    internal bool ApproveByKey() =>
        _question is { } question && Environment.TickCount64 - Interlocked.Read(ref _askedAt) >= TimeToRead && question.TrySetResult(true);

    public IDisposable StepAside()
    {
        Native.SetExtendedStyle(_handle, Native.ClickThrough, true);
        _drawings.StepAside(true);
        return new Back(() => { Native.SetExtendedStyle(_handle, Native.ClickThrough, false); _drawings.StepAside(false); });
    }

    public void PointAt(int x, int y) => Dispatcher.BeginInvoke(() => _ring.ShowAt(x, y));
    public void MovePointer(int x, int y) => Dispatcher.BeginInvoke(() => _ring.MoveTo(x, y));

    public void Draw(Drawing drawing) => Dispatcher.BeginInvoke(() => _drawings.Draw(drawing));
    public void ClearDrawings() => Dispatcher.BeginInvoke(_drawings.Clear);

    private sealed class Back(Action undo) : IDisposable { public void Dispose() => undo(); }

    // ---- updates ----

    private async Task CheckUpdatesSoonAsync()
    {
        await Task.Delay(5000);
        if (!_closing) await CheckForUpdatesAsync(manual: false);
    }

    private void ShowUpdateTexts()
    {
        var ver = _availableUpdate?.Version;
        UpdateItem.Header = ver is not null ? T($"Güncelle (v{ver})", $"Update (v{ver})") : T("Güncelleme denetle", "Check for updates");
        if (ver is not null)
            UpdateText.Text = T($"Yeni sürüm hazır: v{ver}", $"Update available: v{ver}");
        if (!_installingUpdate)
            InstallUpdateButton.Content = T("Güncelle", "Update");
        DismissUpdateButton.Content = T("Sonra", "Later");
        _tray?.UpdateTexts(ver);
    }

    internal void ShowUpdateAvailable(AppUpdater.UpdateAvailable update)
    {
        _availableUpdate = update;
        _updateDismissed = false;
        ShowUpdateTexts();
        if (!_working) UpdatePanel.Visibility = Visibility.Visible;
    }

    private async Task CheckForUpdatesAsync(bool manual)
    {
        if (_checkingUpdate || _installingUpdate || _closing) return;
        _checkingUpdate = true;
        try
        {
            var found = await AppUpdater.CheckAsync(Http, CancellationToken.None);
            if (_closing) return;
            if (found is not null) ShowUpdateAvailable(found);
            else if (manual) ShowStatus(T($"Güncel sürümü kullanıyorsun (v{AppUpdater.CurrentVersion}).", $"You are on the latest version (v{AppUpdater.CurrentVersion})."), "");
        }
        catch (Exception error) when (!manual)
        {
            _ = error; // Automatic background checks stay quiet when offline.
        }
        catch (Exception error)
        {
            ShowStatus(T("Güncelleme denetlenemedi: ", "Could not check for updates: ") + error.Message, "");
        }
        finally { _checkingUpdate = false; }
    }

    private void OnUpdateMenu(object sender, RoutedEventArgs e)
    {
        if (_availableUpdate is not null)
        {
            Open();
            if (!_working) ShowUpdateAvailable(_availableUpdate);
            return;
        }
        Open();
        _ = CheckForUpdatesAsync(manual: true);
    }

    private async void OnInstallUpdate(object sender, RoutedEventArgs e)
    {
        if (_availableUpdate is not { } update || _installingUpdate || _working) return;
        _installingUpdate = true;
        InstallUpdateButton.IsEnabled = DismissUpdateButton.IsEnabled = false;
        InstallUpdateButton.Content = T("İndiriliyor…", "Downloading…");
        try
        {
            bool restart = await AppUpdater.InstallAndRestartAsync(Http, update,
                p => Dispatcher.BeginInvoke(() => InstallUpdateButton.Content = T($"İndiriliyor… %{p}", $"Downloading… {p}%")),
                CancellationToken.None);
            if (restart) { Close(); return; }
            UpdatePanel.Visibility = Visibility.Collapsed;
        }
        catch (Exception error)
        {
            ShowStatus(T("Güncelleme indirilemedi: ", "Could not download update: ") + error.Message, "");
        }
        finally
        {
            _installingUpdate = false;
            InstallUpdateButton.IsEnabled = DismissUpdateButton.IsEnabled = true;
            ShowUpdateTexts();
        }
    }

    private void OnDismissUpdate(object sender, RoutedEventArgs e)
    {
        _updateDismissed = true;
        UpdatePanel.Visibility = Visibility.Collapsed;
    }

    private void OpenSetupWizard()
    {
        if (_settingsOpen || _working) return;
        _settingsOpen = true;
        bool wasFollowing = _following is not null;
        if (wasFollowing) SetFollowing(false);
        Motion.Reveal(StatusPanel, false);
        var window = new SetupWindow(_settings, Http) { Owner = this };
        window.ShowDialog();
        _settingsOpen = false;
        if (window.Outcome == SetupOutcome.Completed)
        {
            _settings = window.Result;
            Texts.Language = _settings.Language!;
            ShowTexts();
            PrepareSpeech();
        }
        else if (window.Outcome == SetupOutcome.Skipped)
        {
            _settings = window.Result;
        }
        if (wasFollowing && !_micMuted && Speech.IsInstalled) SetFollowing(true);
        Goal.Focus();
    }

    private void OnSetupWizard(object sender, RoutedEventArgs e)
    {
        _listening?.Cancel.Cancel();
        OpenSetupWizard();
    }

    // ---- settings ----

    private void OpenSettings(string problem = "")
    {
        if (_settingsOpen) return;
        _settingsOpen = true;
        bool wasFollowing = _following is not null;
        if (wasFollowing) SetFollowing(false);
        Motion.Reveal(StatusPanel, false);
        var window = new SettingsWindow(_settings, SetShortcut, problem, onForget: () => _session = new(), chatGpt: _chatGpt) { Owner = this };
        double left = Left + (ActualWidth - window.Width) / 2;
        double top = Top + ActualHeight + 10;
        var work = System.Windows.Forms.Screen.FromHandle(_handle).WorkingArea;
        var dpi = VisualTreeHelper.GetDpi(this);
        double minX = work.Left / dpi.DpiScaleX + 8, maxX = Math.Max(minX, work.Right / dpi.DpiScaleX - window.Width - 8);
        double minY = work.Top / dpi.DpiScaleY + 8, maxY = Math.Max(minY, work.Bottom / dpi.DpiScaleY - window.Height - 8);
        window.Left = Math.Clamp(left, minX, maxX);
        window.Top = Math.Clamp(top, minY, maxY);
        bool saved = window.ShowDialog() == true;
        _settingsOpen = false;
        if (saved)
        {
            _settings = window.Result;
            Texts.Language = _settings.Language!;
            ShowTexts();
            PrepareSpeech();
        }
        if (wasFollowing && !_micMuted && Speech.IsInstalled) SetFollowing(true);
        if (saved) Goal.Focus();
    }

    // ---- buttons ----

    private void OnSpeechLanguage(object sender, RoutedEventArgs e)
    {
        bool wasFollowing = _following is not null;
        if (wasFollowing) SetFollowing(false);
        _settings = _settings with { Speech = Speech == SpeechModel.Turkish ? Texts.English : Texts.Turkish };
        ShowTexts();
        PrepareSpeech();
        try { _settings.Save(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { ShowStatus(T("Kaydedilemedi: ", "Could not save: ") + error.Message, ""); }
        if (wasFollowing && !_micMuted && Speech.IsInstalled) SetFollowing(true);
    }

    private async void OnStart(object sender, RoutedEventArgs e)
    {
        Goal.Focus();
        if (_listening is not null || Goal.Text.Trim().Length == 0) await ToggleListeningAsync();
        else await StartAsync();
    }

    private void OnMenu(object sender, RoutedEventArgs e)
    {
        MenuButton.ContextMenu!.PlacementTarget = MenuButton;
        MenuButton.ContextMenu.IsOpen = true;
    }

    private void OnSettings(object sender, RoutedEventArgs e)
    {
        _listening?.Cancel.Cancel();
        OpenSettings();
    }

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
        if (_running is not null || _following is not null)
        {
            bool turnOn = _following is null;
            _micMuted = !turnOn;
            SetFollowing(turnOn);
            return;
        }
        if (_sessionActive && Speech.IsInstalled)
        {
            _micMuted = false;
            SetFollowing(true);
            return;
        }
        Goal.Focus();
        await ToggleListeningAsync();
    }

    private void OnGoalChanged(object sender, TextChangedEventArgs e) => ShowButtons();

    private void OnStop(object sender, RoutedEventArgs e) { _running?.Cancel(); ShowFacts(); }
    private void OnAllow(object sender, RoutedEventArgs e) => _question?.TrySetResult(true);
    private void OnRefuse(object sender, RoutedEventArgs e) => _question?.TrySetResult(false);
    private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnClose(object sender, RoutedEventArgs e) => Close();
    private void OnDrag(object sender, MouseButtonEventArgs e) { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); }
}
