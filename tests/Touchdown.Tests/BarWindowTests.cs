using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Threading;
using Touchdown.UI;

namespace Touchdown.Tests;

/// <summary>Opens the real bar for a moment; sends no mouse or keyboard input.</summary>
[Apartment(ApartmentState.STA)]
public class BarWindowTests
{
    [DllImport("user32.dll")] private static extern bool GetWindowDisplayAffinity(IntPtr window, out uint affinity);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Native.Point point);

    private BarWindow _bar = null!;
    private IntPtr _handle;

    [SetUp]
    public void Open()
    {
        _bar = new BarWindow { ShowActivated = false };
        SetLanguage(Texts.Turkish);
        _bar.Show();
        _handle = new WindowInteropHelper(_bar).Handle;
        Pump(200);
    }

    [TearDown]
    public void Close() => _bar.Close();

    private static void Pump(int ms)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private void SetLanguage(string language)
    {
        Texts.Language = language;
        _bar.ShowTexts();
    }

    private T Part<T>(string name) where T : FrameworkElement => (T)_bar.FindName(name);

    [Test]
    public void Bar_IsLeftOutOfScreenshots()
    {
        Assert.That(GetWindowDisplayAffinity(_handle, out var affinity));
        Assert.That(affinity, Is.EqualTo(0x11));
    }

    [Test]
    public void AgentClicks_FallThroughTheBar_OnlyWhileItStepsAside()
    {
        Native.GetWindowRect(_handle, out var r);
        var middle = new Native.Point { X = (r.Left + r.Right) / 2, Y = (r.Top + r.Bottom) / 2 };
        Assert.That(WindowFromPoint(middle), Is.EqualTo(_handle));
        using (_bar.StepAside())
            Assert.That(WindowFromPoint(middle), Is.Not.EqualTo(_handle));
        Assert.That(WindowFromPoint(middle), Is.EqualTo(_handle));
    }

    [TestCase("İzin ver  ·  Tab", true)]
    [TestCase("Yapma", false)]
    public void Question_ReturnsTheUsersChoice(string button, bool expected)
    {
        _bar.ShowWorking(true);
        var answer = Task.Run(() => _bar.AskAsync("Şuna tıklansın mı?\nSatın al", default));
        Pump(200);
        var panel = Part<StackPanel>("QuestionPanel");
        Assert.That(panel.Visibility, Is.EqualTo(Visibility.Visible));
        Assert.That(answer.IsCompleted, Is.False);
        var choice = panel.Children.OfType<StackPanel>().Single().Children.OfType<Button>().Single(b => (string)b.Content == button);
        choice.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Pump(500);
        Assert.That(answer.IsCompletedSuccessfully);
        Assert.That(answer.Result, Is.EqualTo(expected));
        Assert.That(panel.Visibility, Is.EqualTo(Visibility.Collapsed));
    }

    [Test]
    public void Tab_AllowsAnOpenQuestion_ButNotOneThatJustAppeared()
    {
        _bar.ShowWorking(true);
        Assert.That(_bar.ApproveByKey(), Is.False, "nothing is asked");
        var answer = Task.Run(() => _bar.AskAsync("Şuna tıklansın mı?\nSatın al", default));
        Pump(300);
        Assert.That(_bar.ApproveByKey(), Is.False, "the user may have been typing");
        Assert.That(answer.IsCompleted, Is.False);
        Pump(BarWindow.TimeToRead);
        Assert.That(_bar.ApproveByKey(), Is.True);
        Pump(300);
        Assert.That(answer.IsCompletedSuccessfully && answer.Result);
        Assert.That(_bar.ApproveByKey(), Is.False, "it is answered");
    }

    private static void Save(FrameworkElement source, string path)
    {
        var picture = new System.Windows.Media.Imaging.RenderTargetBitmap((int)(source.ActualWidth * 2), (int)(source.ActualHeight * 2), 192, 192, System.Windows.Media.PixelFormats.Pbgra32);
        picture.Render(source);
        using var file = File.Create(path);
        new System.Windows.Media.Imaging.PngBitmapEncoder { Frames = { System.Windows.Media.Imaging.BitmapFrame.Create(picture) } }.Save(file);
    }

    /// <summary>Draws the bar for the project page. Runs only when TOUCHDOWN_PICTURES names a folder. Shows made-up text, never the real screen.</summary>
    [Test]
    public void Pictures()
    {
        var folder = Environment.GetEnvironmentVariable("TOUCHDOWN_PICTURES");
        if (string.IsNullOrEmpty(folder)) Assert.Ignore("TOUCHDOWN_PICTURES is not set");
        void Draw(string name)
        {
            Pump(300);
            var source = System.Windows.Media.VisualTreeHelper.GetChild(_bar, 0) as FrameworkElement;
            Save(source!, Path.Combine(folder!, name + ".png"));
        }
        foreach (var language in new[] { Texts.English, Texts.Turkish })
        {
            SetLanguage(language);
            Pump(300);
            Part<TextBox>("Goal").Text = Texts.T("Lichess'te bilgisayara karşı bir maç oyna", "Play a game against the computer on Lichess");
            Draw("ready-" + language);
            Part<TextBox>("Goal").Text = Texts.T("Atımı neden kaybettim?", "Why did I lose my knight?");
            Draw("question-" + language);
            _bar.ShowWorking(true, Texts.T("Öğretmenime ödevi gönder", "Send my homework to my teacher"));
            _ = _bar.AskAsync(Texts.T("\"Gönder\" düğmesine tıklansın mı?\nPencere: Posta", "Click \"Send\"?\nWindow: Mail"), default);
            Pump(300);
            Part<TextBlock>("Facts").Text = Texts.T("Seni bekliyor  ·  4. adım  ·  0:21  ·  0,004 dolar", "Waiting for you  ·  Step 4  ·  0:21  ·  $0.004");
            Draw("approval-" + language);
            Part<Button>("AllowButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump(200);
            _bar.ShowWorking(true, Texts.T("Lichess'te bilgisayara karşı bir maç oyna", "Play a game against the computer on Lichess"));
            Part<TextBlock>("Facts").Text = Texts.T("Yapıyor  ·  8. adım  ·  0:39  ·  0,008 dolar", "Working  ·  Step 8  ·  0:39  ·  $0.008");
            _bar.AddStep(Texts.T("e4 oynandı, rakip bekleniyor.", "Played e4, waiting for the other side."));
            _bar.AddStep(Texts.T("Rakip e5 oynadı.", "The other side played e5."));
            _bar.AddStep(Texts.T("Sıra bizde. At g1'den f3'e oynanıyor.", "Our turn. Moving the knight from g1 to f3."));
            Draw("working-" + language);
            _bar.ShowResult(new RunResult(Ending.Finished, Texts.T("Oyunu şah mat ile kazandık.", "Won the game by checkmate."), 24, 0.031, TimeSpan.FromSeconds(233)));
        }
    }

    [Test]
    public void English_IsUsedEverywhere()
    {
        SetLanguage(Texts.English);
        _bar.ShowResult(new RunResult(Ending.Finished, "I won the game.", 12, 0.05, TimeSpan.FromSeconds(83)));
        Assert.That(Part<TextBlock>("StatusText").Text, Is.EqualTo("Done: I won the game."));
        Assert.That(Part<TextBlock>("Note").Text, Is.EqualTo("Step 12  ·  1:23  ·  $0.050"));
        const string onlyTurkish = "çğışöüÇĞİŞÖÜ";
        foreach (var name in new[] { "StopButton", "AllowButton", "RefuseButton" })
            Assert.That((string)Part<ContentControl>(name).Content, Is.Not.Empty.And.Not.EqualTo("Durdur").And.Not.EqualTo("Yapma"));
        foreach (var name in new[] { "Hint", "StartText" })
            Assert.That(Part<TextBlock>(name).Text.IndexOfAny(onlyTurkish.ToCharArray()), Is.EqualTo(-1), name);
    }

    [Test]
    public void Result_IsShownAndTheBarIsReadyAgain()
    {
        _bar.ShowWorking(true);
        Assert.That(Part<Button>("StopButton").Visibility, Is.EqualTo(Visibility.Visible));
        _bar.ShowResult(new RunResult(Ending.Finished, "Maçı kazandım.", 12, 0.05, TimeSpan.FromSeconds(83)));
        Pump(400);
        Assert.That(Part<StackPanel>("StatusPanel").Visibility, Is.EqualTo(Visibility.Collapsed));
        Assert.That(Part<System.Windows.Shapes.Path>("Dot").ToolTip, Is.EqualTo("Maçı kazandım.\n12. adım  ·  1:23  ·  0,050 dolar"));
        Assert.That(Part<TextBox>("Goal").Visibility, Is.EqualTo(Visibility.Visible));
        Assert.That(Part<Button>("StopButton").Visibility, Is.EqualTo(Visibility.Collapsed));
    }

    [Test]
    public void MainButton_SpeaksWhenEmpty_AndStartsWhenWritten()
    {
        Assert.That(Part<TextBlock>("StartText").Text, Is.EqualTo("Konuş"));
        Part<TextBox>("Goal").Text = "Lichess aç";
        Assert.That(Part<TextBlock>("StartText").Text, Is.EqualTo("Başlat"));
        Assert.That(Part<Button>("MicButton").Visibility, Is.EqualTo(Visibility.Visible));
    }

    [Test]
    public void DirectionsCanBeTyped_OnlyWhileItWorks_AndAreNotLostAtTheEnd()
    {
        Assert.That(Part<Border>("SteerPanel").Visibility, Is.EqualTo(Visibility.Collapsed));
        Assert.That(Part<Button>("SteerButton").Visibility, Is.EqualTo(Visibility.Collapsed));
        _bar.ShowWorking(true, "iş");
        Assert.That(Part<Button>("SteerButton").Visibility, Is.EqualTo(Visibility.Visible));
        Assert.That(Part<Border>("SteerPanel").Visibility, Is.EqualTo(Visibility.Collapsed));
        Part<Button>("SteerButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Assert.That(Part<Border>("SteerPanel").Visibility, Is.EqualTo(Visibility.Visible));
        Part<TextBox>("Steer").Text = "bir de tarihi yaz";
        _bar.ShowResult(new RunResult(Ending.Finished, "Bitti.", 1, 0, TimeSpan.Zero));
        Assert.That(Part<TextBox>("Goal").Text, Is.EqualTo("bir de tarihi yaz"));
    }

    [Test]
    public void OnlyTheLatestStep_IsShown_InCompactBar()
    {
        Assert.That(_bar.Width, Is.LessThanOrEqualTo(420));
        _bar.ShowWorking(true, "iş");
        foreach (var step in new[] { "1", "2", "2", "3", "4" }) _bar.AddStep(step);
        Assert.That(Part<StackPanel>("Steps").Children.OfType<TextBlock>().Select(t => t.Text), Is.EqualTo(new[] { "4" }));
    }

    [Test]
    public void PauseOnTouch_IsOffByDefault()
    {
        Assert.That(new AppSettings().PauseOnTouch, Is.False);
        Assert.DoesNotThrow(() => _bar.OnUserTouch());
    }

    [Test]
    public void StandbyHeard_StartsNextTaskOnlyForMultiWordSpeech_WhenGoalIsEmpty()
    {
        var received = new List<string>();
        _bar.OnStandbyGoal = received.Add;
        _bar.Heard("merhaba");
        _bar.Heard("dur");
        Assert.That(received, Is.Empty);

        Part<TextBox>("Goal").Text = "yazıyorum";
        _bar.Heard("şimdi bunu aç");
        Assert.That(received, Is.Empty);

        Part<TextBox>("Goal").Text = "";
        _bar.Heard("şimdi not defterini aç");
        Assert.That(received, Is.EqualTo(new[] { "şimdi not defterini aç" }));
        Assert.That(Part<TextBox>("Goal").Text, Is.EqualTo("şimdi not defterini aç"));
    }

    [Test]
    public void UpdateBanner_AppearsWhenUpdateIsFound_AndCanBeDismissed()
    {
        var panel = Part<DockPanel>("UpdatePanel");
        Assert.That(panel.Visibility, Is.EqualTo(Visibility.Collapsed));
        _bar.ShowUpdateAvailable(new AppUpdater.UpdateAvailable("0.99.0", "https://example.com/Touchdown-Setup.exe"));
        Assert.That(panel.Visibility, Is.EqualTo(Visibility.Visible));
        Assert.That(Part<TextBlock>("UpdateText").Text, Does.Contain("v0.99.0"));
        SetLanguage(Texts.English);
        Assert.That(Part<TextBlock>("UpdateText").Text, Is.EqualTo("Update available: v0.99.0"));
        Part<Button>("DismissUpdateButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Assert.That(panel.Visibility, Is.EqualTo(Visibility.Collapsed));
    }

    [Test]
    public void StreamingBubble_UpdatesInPlace_AndFinishesWithoutDuplicate()
    {
        var layer = new DrawingLayer();
        try
        {
            layer.BeginTurn();
            layer.Stream("Evet.", 400, 80);
            Assert.That(layer.HasStream, Is.True);
            Assert.That(layer.Notes, Has.Count.EqualTo(1));
            layer.Stream("Evet. AnimeForge için araştırma yapıyordum.", 400, 80);
            Assert.That(layer.Notes, Has.Count.EqualTo(1));
            layer.FinishStream("Evet. AnimeForge için araştırma yapıyordum.", 400, 80);
            Assert.That(layer.HasStream, Is.False);
            Assert.That(layer.Notes, Has.Count.EqualTo(1));
        }
        finally { layer.Close(); }
    }

    [Test]
    public void AgentCursor_MovesClicksAndHidesCleanly()
    {
        var cursor = new PointerRing();
        try
        {
            cursor.Show();
            cursor.MoveTo(300, 300);
            Assert.That(cursor.Opacity, Is.EqualTo(1));
            cursor.ShowAt(350, 350);
            cursor.HideCursor();
        }
        finally { cursor.Close(); }
    }

    [Test]
    public void Settings_OpenInBothLanguages_AndMarkTheChosenModel()
    {
        foreach (var language in new[] { Texts.English, Texts.Turkish })
        {
            Texts.Language = language;
            var window = new SettingsWindow(new AppSettings(), _ => true) { ShowActivated = false };
            window.Show();
            var cards = ((System.Windows.Controls.Primitives.UniformGrid)window.FindName("Cards")).Children.OfType<RadioButton>().ToList();
            Assert.That(cards.Single(c => c.IsChecked == true).Tag, Is.EqualTo(new AppSettings().Model));
            var folder = Environment.GetEnvironmentVariable("TOUCHDOWN_PICTURES");
            foreach (var section in new[] { "General", "Personal", "Model", "Speech", "Privacy" })
            {
                ((RadioButton)window.FindName(section + "Section")).IsChecked = true;
                Pump(60);
                Assert.That(((StackPanel)window.FindName(section + "Panel")).Visibility, Is.EqualTo(Visibility.Visible));
                var panel = (StackPanel)window.FindName(section + "Panel");
                Assert.That(panel.Children.OfType<FrameworkElement>().Sum(c => c.DesiredSize.Height), Is.LessThanOrEqualTo(((FrameworkElement)panel.Parent).ActualHeight), section + " must fit");
                if (!string.IsNullOrEmpty(folder)) Save((FrameworkElement)window.Content, Path.Combine(folder, $"settings-{section}-{language}.png"));
            }
            window.Close();
        }
    }

    [Test]
    public void SetupWindow_OpensInBothLanguages_AndStepsCleanly()
    {
        using var http = new System.Net.Http.HttpClient();
        foreach (var language in new[] { Texts.Turkish, Texts.English })
        {
            Texts.Language = language;
            var wizard = new SetupWindow(new AppSettings(), http) { ShowActivated = false };
            wizard.Show();
            Pump(60);
            Assert.That(((StackPanel)wizard.FindName("Step1Panel")).Visibility, Is.EqualTo(Visibility.Visible));
            ((Button)wizard.FindName("PrimaryButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump(60);
            Assert.That(((StackPanel)wizard.FindName("Step2Panel")).Visibility, Is.EqualTo(Visibility.Visible));
            wizard.Close();
        }
    }

    [Test]
    public void Working_CollapsesToMiniPill_AndExpandsOnHoverQuestionAndSteer()
    {
        Assert.That(_bar.IsMiniMode, Is.False);
        Assert.That(_bar.Width, Is.EqualTo(BarWindow.FullWidth));

        _bar.ShowWorking(true, "2048 oyna");
        Pump(60);
        Assert.That(_bar.IsMiniMode, Is.True);
        Assert.That(_bar.Width, Is.EqualTo(BarWindow.MiniWidth));
        Assert.That(BarWindow.MiniWidth, Is.LessThanOrEqualTo(150));
        Assert.That(_bar.ActualHeight, Is.LessThanOrEqualTo(32));
        Assert.That(Part<DockPanel>("MiniRow").Visibility, Is.EqualTo(Visibility.Visible));
        Assert.That(Part<StackPanel>("FullContent").Visibility, Is.EqualTo(Visibility.Collapsed));
        Assert.That(Part<TextBlock>("MiniText").Text, Is.EqualTo("2048 oyna"));

        _bar.AddStep("Sağa kaydırıldı");
        Assert.That(Part<TextBlock>("MiniText").Text, Is.EqualTo("Sağa kaydırıldı"));

        _bar.SetHoverExpanded(true);
        Assert.That(_bar.IsMiniMode, Is.False);
        Assert.That(_bar.Width, Is.EqualTo(BarWindow.FullWidth));
        Assert.That(Part<StackPanel>("FullContent").Visibility, Is.EqualTo(Visibility.Visible));

        _bar.SetHoverExpanded(false);
        Assert.That(_bar.IsMiniMode, Is.True);
        Assert.That(_bar.Width, Is.EqualTo(BarWindow.MiniWidth));

        var answer = Task.Run(() => _bar.AskAsync("Şuna tıklansın mı?\nSatın al", default));
        Pump(200);
        Assert.That(_bar.IsMiniMode, Is.False);
        Assert.That(Part<StackPanel>("QuestionPanel").Visibility, Is.EqualTo(Visibility.Visible));
        Part<Button>("AllowButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Pump(300);
        Assert.That(answer.IsCompletedSuccessfully && answer.Result);
        Assert.That(_bar.IsMiniMode, Is.True);

        Part<Button>("SteerButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Assert.That(_bar.IsMiniMode, Is.False);
        Assert.That(Part<Border>("SteerPanel").Visibility, Is.EqualTo(Visibility.Visible));
        Part<Button>("SteerButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Assert.That(_bar.IsMiniMode, Is.True);

        _bar.ShowResult(new RunResult(Ending.Finished, "Bitti.", 3, 0.01, TimeSpan.FromSeconds(5)));
        Assert.That(_bar.IsMiniMode, Is.False);
        Assert.That(_bar.Width, Is.EqualTo(BarWindow.FullWidth));
    }

    [Test]
    public void SpeechCaption_IsHiddenFromScreenshots_AndDisplaysAndHidesText()
    {
        var caption = new SpeechCaption();
        try
        {
            caption.ShowText("dur bekle…", _handle, SpeechCaption.CaptionKind.Live);
            Pump(100);
            var handle = new WindowInteropHelper(caption).Handle;
            Assert.That(GetWindowDisplayAffinity(handle, out var affinity));
            Assert.That(affinity, Is.EqualTo(0x11));
            Assert.That(caption.IsShown, Is.True);
            Assert.That(caption.CurrentText, Is.EqualTo("dur bekle…"));

            caption.HideNow();
            Assert.That(caption.IsShown, Is.False);
        }
        finally { caption.Close(); }
    }

    [Test]
    public void FastCapture_DefaultsToOff_AndAppearsInSettings()
    {
        Assert.That(new AppSettings().FastCapture, Is.False);
        var window = new SettingsWindow(new AppSettings(), _ => true) { ShowActivated = false };
        try
        {
            window.Show();
            var box = (CheckBox)window.FindName("FastCaptureBox");
            Assert.That(box.IsChecked, Is.False);
        }
        finally { window.Close(); }
    }

    private static Touchdown.Speech.SpeechModel MissingVoiceFor(string lang) =>
        new(lang, "test", "nonexistent-test-" + Guid.NewGuid().ToString("N"), "https://example.test/", ".onnx", [("model.onnx", "00")]);

    [TestCase(Texts.Turkish, Texts.English)]
    [TestCase(Texts.English, Texts.Turkish)]
    public void SetupWindow_ChangingLanguageAndClosing_PreservesOriginalLanguageAndSavesNothing(string initial, string other)
    {
        using var http = new System.Net.Http.HttpClient();
        var originalGlobal = Texts.Language;
        try
        {
            Texts.Language = initial;
            int saveCalls = 0, keySaveCalls = 0;
            var wizard = new SetupWindow(new AppSettings(Language: initial, SetupDone: false), http,
                saveSettings: _ => saveCalls++,
                saveKey: _ => keySaveCalls++,
                hasSavedKey: () => false,
                voiceFor: MissingVoiceFor) { ShowActivated = false };
            wizard.Show();
            Pump(60);

            var otherChoice = (RadioButton)wizard.FindName(other == Texts.Turkish ? "TurkishChoice" : "EnglishChoice");
            otherChoice.IsChecked = true;
            Pump(60);

            // Wizard previews the newly chosen language locally without mutating global Texts.Language.
            var expectedTitle = other == Texts.Turkish ? "Touchdown'a hoş geldin" : "Welcome to Touchdown";
            Assert.That(((TextBlock)wizard.FindName("WelcomeTitle")).Text, Is.EqualTo(expectedTitle));
            Assert.That(Texts.Language, Is.EqualTo(initial));

            ((Button)wizard.FindName("CloseButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump(60);

            Assert.That(Texts.Language, Is.EqualTo(initial));
            Assert.That(wizard.Outcome, Is.EqualTo(SetupOutcome.Cancelled));
            Assert.That(saveCalls, Is.Zero);
            Assert.That(keySaveCalls, Is.Zero);
            Assert.That(wizard.Result.SetupDone, Is.False);
        }
        finally { Texts.Language = originalGlobal; }
    }

    [TestCase(Texts.Turkish, "Ayarlar kaydedilemedi:")]
    [TestCase(Texts.English, "Could not save settings:")]
    public void SetupWindow_WhenSaveFails_ShowsLocalizedError_AndDoesNotShowReadyStep(string language, string expectedErrorPrefix)
    {
        using var http = new System.Net.Http.HttpClient();
        var originalGlobal = Texts.Language;
        try
        {
            Texts.Language = language;
            var wizard = new SetupWindow(new AppSettings(Language: language, SetupDone: false), http,
                saveSettings: _ => throw new IOException("disk full"),
                saveKey: _ => { },
                hasSavedKey: () => false,
                voiceFor: MissingVoiceFor) { ShowActivated = false };
            wizard.Show();
            Pump(60);

            // Step 0 deliberate skip fails to save -> error shown, window stays open and Cancelled.
            ((Button)wizard.FindName("SkipButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump(60);
            Assert.That(wizard.IsVisible, Is.True);
            Assert.That(wizard.Outcome, Is.EqualTo(SetupOutcome.Cancelled));
            Assert.That(((TextBlock)wizard.FindName("SaveError")).Visibility, Is.EqualTo(Visibility.Visible));
            Assert.That(((TextBlock)wizard.FindName("SaveError")).Text, Does.Contain(expectedErrorPrefix).And.Contain("disk full"));

            // Step 0 -> Step 1 -> Skip voice (attempt complete) fails to save -> Ready step must NOT be shown.
            ((Button)wizard.FindName("PrimaryButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump(60);
            Assert.That(((StackPanel)wizard.FindName("Step2Panel")).Visibility, Is.EqualTo(Visibility.Visible));
            ((Button)wizard.FindName("SkipButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump(60);

            Assert.That(((StackPanel)wizard.FindName("Step3Panel")).Visibility, Is.EqualTo(Visibility.Collapsed));
            Assert.That(((StackPanel)wizard.FindName("Step2Panel")).Visibility, Is.EqualTo(Visibility.Visible));
            Assert.That(((TextBlock)wizard.FindName("SaveError")).Visibility, Is.EqualTo(Visibility.Visible));
            Assert.That(((TextBlock)wizard.FindName("SaveError")).Text, Does.Contain(expectedErrorPrefix).And.Contain("disk full"));
            Assert.That(wizard.Outcome, Is.EqualTo(SetupOutcome.Cancelled));
            wizard.Close();
        }
        finally { Texts.Language = originalGlobal; }
    }

    [TestCase(Texts.Turkish, Texts.English)]
    [TestCase(Texts.English, Texts.Turkish)]
    public void SetupWindow_DeliberateSkipAndComplete_SaveSeparatelyAndConsistently(string initial, string target)
    {
        using var http = new System.Net.Http.HttpClient();
        var originalGlobal = Texts.Language;
        try
        {
            Texts.Language = initial;

            // Deliberate skip on Step 0 saves SetupDone=true without changing language and without showing Step 3.
            AppSettings? skippedSaved = null;
            var skipWizard = new SetupWindow(new AppSettings(Language: initial, Speech: initial, SetupDone: false), http,
                saveSettings: s => skippedSaved = s,
                saveKey: _ => { },
                hasSavedKey: () => false,
                voiceFor: MissingVoiceFor) { ShowActivated = false };
            skipWizard.Show();
            Pump(60);
            ((RadioButton)skipWizard.FindName(target == Texts.Turkish ? "TurkishChoice" : "EnglishChoice")).IsChecked = true;
            ((Button)skipWizard.FindName("SkipButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump(60);
            Assert.That(skipWizard.Outcome, Is.EqualTo(SetupOutcome.Skipped));
            Assert.That(skippedSaved?.SetupDone, Is.True);
            Assert.That(skippedSaved?.Language, Is.EqualTo(initial));
            Assert.That(Texts.Language, Is.EqualTo(initial));

            // Full completion saves chosen language + SetupDone=true and shows Ready step.
            AppSettings? completedSaved = null;
            var completeWizard = new SetupWindow(new AppSettings(Language: initial, Speech: initial, SetupDone: false), http,
                saveSettings: s => completedSaved = s,
                saveKey: _ => { },
                hasSavedKey: () => false,
                voiceFor: MissingVoiceFor) { ShowActivated = false };
            completeWizard.Show();
            Pump(60);
            ((RadioButton)completeWizard.FindName(target == Texts.Turkish ? "TurkishChoice" : "EnglishChoice")).IsChecked = true;
            ((Button)completeWizard.FindName("PrimaryButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump(60);
            ((Button)completeWizard.FindName("SkipButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump(60);
            Assert.That(completeWizard.Outcome, Is.EqualTo(SetupOutcome.Completed));
            Assert.That(((StackPanel)completeWizard.FindName("Step3Panel")).Visibility, Is.EqualTo(Visibility.Visible));
            Assert.That(completedSaved?.SetupDone, Is.True);
            Assert.That(completedSaved?.Language, Is.EqualTo(target));
            Assert.That(completedSaved?.Speech, Is.EqualTo(target));
            Assert.That(Texts.Language, Is.EqualTo(initial)); // caller (BarWindow) applies global language
            completeWizard.Close();
        }
        finally { Texts.Language = originalGlobal; }
    }

    [Test]
    public void UserInput_DisposesHooksCleanly()
    {
        using var input = new UserInput(() => { }, () => { }, () => { }, () => false);
        Assert.DoesNotThrow(input.Dispose);
        Assert.DoesNotThrow(input.Dispose);
    }

    [Test]
    public void Settings_ProviderToggle_SwitchesOpenRouterAndChatGpt_AndPreservesFields()
    {
        var tempAuth = Path.Combine(Path.GetTempPath(), "touchdown-cgpt-ui-" + Guid.NewGuid().ToString("N") + ".bin");
        try
        {
            var session = new Touchdown.ChatGPT.ChatGPTSession(new Touchdown.ChatGPT.ChatGPTTokenStore(tempAuth));
            var initial = new AppSettings(Provider: AppSettings.OpenRouterProvider, DailyBudget: 7.5, PrivacyShield: true, BorrowPointer: true, StreamActions: true);
            var window = new SettingsWindow(initial, _ => true, chatGpt: session) { ShowActivated = false };
            window.Show();
            Pump(60);
            ((RadioButton)window.FindName("ModelSection")).IsChecked = true;
            Pump(60);
            Assert.That(((StackPanel)window.FindName("OpenRouterFields")).Visibility, Is.EqualTo(Visibility.Visible));
            Assert.That(((StackPanel)window.FindName("ChatGptFields")).Visibility, Is.EqualTo(Visibility.Collapsed));

            ((RadioButton)window.FindName("ChatGptChoice")).IsChecked = true;
            Pump(60);
            Assert.That(((StackPanel)window.FindName("OpenRouterFields")).Visibility, Is.EqualTo(Visibility.Collapsed));
            Assert.That(((StackPanel)window.FindName("ChatGptFields")).Visibility, Is.EqualTo(Visibility.Visible));
            window.Close();
        }
        finally { if (File.Exists(tempAuth)) File.Delete(tempAuth); }
    }

    [Test]
    public void BarWindow_Open_BringsOffScreenBarBackOnScreen()
    {
        _bar.Left = 99999;
        _bar.Top = 99999;
        _bar.EnsureOnScreen();
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(_bar);
        var centerPx = new System.Drawing.Point(
            (int)Math.Round((_bar.Left + _bar.Width / 2) * dpi.DpiScaleX),
            (int)Math.Round((_bar.Top + 20) * dpi.DpiScaleY));
        Assert.That(System.Windows.Forms.Screen.AllScreens.Any(s => s.WorkingArea.Contains(centerPx)), Is.True);
    }
}
