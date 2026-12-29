using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Touchdown.Speech;

namespace Touchdown.UI;

public enum SetupOutcome { Cancelled, Skipped, Completed }

/// <summary>Modern dark first-run setup wizard for language, OpenRouter key, and the recommended offline voice model.</summary>
public partial class SetupWindow : Window
{
    private readonly HttpClient _http;
    private readonly Action<AppSettings> _saveSettings;
    private readonly Action<string> _saveKey;
    private readonly Func<bool> _hasSavedKey;
    private readonly Func<string, SpeechModel> _voiceFor;
    private int _step;
    private bool _downloading;
    private CancellationTokenSource? _downloadCts;
    private bool _ready;
    private string _pendingKey = "";

    public AppSettings Result { get; private set; }
    public SetupOutcome Outcome { get; private set; } = SetupOutcome.Cancelled;

    public SetupWindow(AppSettings settings, HttpClient http)
        : this(settings, http, null, null, null, null) { }

    internal SetupWindow(
        AppSettings settings,
        HttpClient http,
        Action<AppSettings>? saveSettings = null,
        Action<string>? saveKey = null,
        Func<bool>? hasSavedKey = null,
        Func<string, SpeechModel>? voiceFor = null)
    {
        InitializeComponent();
        Result = settings;
        _http = http;
        _saveSettings = saveSettings ?? (s => s.Save());
        _saveKey = saveKey ?? KeyStore.Save;
        _hasSavedKey = hasSavedKey ?? (() => KeyStore.Load() is not null);
        _voiceFor = voiceFor ?? SpeechModel.For;

        var initialLanguage = settings.Language ?? Texts.Language;
        (initialLanguage == Texts.Turkish ? TurkishChoice : EnglishChoice).IsChecked = true;
        _ready = true;
        RefreshTexts();
        ShowStep(0);
        Closing += (_, _) => _downloadCts?.Cancel();
    }

    private string ChosenLanguage => TurkishChoice.IsChecked == true ? Texts.Turkish : Texts.English;
    private SpeechModel ChosenVoice => _voiceFor(ChosenLanguage);
    private string L(string turkish, string english) => ChosenLanguage == Texts.Turkish ? turkish : english;

    private void OnLanguageChanged(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        SaveError.Visibility = Visibility.Collapsed;
        RefreshTexts();
        ShowStep(_step);
    }

    private void RefreshTexts()
    {
        Title = L("Touchdown Kurulumu", "Touchdown Setup");
        WelcomeTitle.Text = L("Touchdown'a hoş geldin", "Welcome to Touchdown");
        WelcomeSub.Text = L("Bir dakikada hazır: dilini seç, OpenRouter anahtarını gir ve çevrimdışı ses modelini kur.", "Ready in a minute: pick your language, add your OpenRouter key, and set up offline speech.");
        LanguageLabel.Text = L("Dil", "Language");
        KeyLabel.Text = L("OpenRouter API anahtarı (sk-or-...)", "OpenRouter API key (sk-or-...)");
        KeySavedText.Text = L("Kayıtlı ✓", "Saved ✓");
        KeySavedBadge.Visibility = _hasSavedKey() ? Visibility.Visible : Visibility.Collapsed;

        VoiceTitle.Text = L("Çevrimdışı ses modeli", "Offline speech model");
        VoiceSub.Text = L("Konuşarak görev vermek ve çalışırken sesle yönlendirmek için önerilir. Yalnız bir kez iner, güncellemelerde silinmez.", "Recommended for speaking tasks and steering while Touchdown works. Downloads once and stays across updates.");
        VoiceCardTitle.Text = ChosenLanguage == Texts.Turkish ? L("Türkçe ses modeli (68 MB)", "Turkish speech model (68 MB)") : L("İngilizce ses modeli (68 MB)", "English speech model (68 MB)");
        VoiceCardDesc.Text = L("Sesin bu bilgisayarda yazıya çevrilir, hiçbir sunucuya gönderilmez. Yarım kalırsa kaldığı yerden devam eder.", "Your voice is transcribed locally on this PC and never sent to any server. Resumes automatically if interrupted.");

        ReadyTitle.Text = L("Hazırsın!", "You're ready!");
        ReadySub.Text = L("Touchdown ekranın üstünde ince bir çubuk ve sistem tepsisinde simge olarak çalışır.", "Touchdown sits as a slim floating bar at the top of your screen and in the system tray.");
        ReadyTip1.Text = L("• Kısayol: Ctrl+Alt+Boşluk ile çubuğu açıp konuşabilirsin.", "• Shortcut: press Ctrl+Alt+Space to open the bar and speak.");
        ReadyTip2.Text = L("• Çalışırken de sesle yön verebilir veya Esc'ye iki kez basarak durdurabilirsin.", "• You can steer by voice while it works, or press Esc twice to stop.");
        ReadyTip3.Text = L("• Çoklu monitör ve otomatik güncellemeler varsayılan olarak açık.", "• Multi-monitor tracking and automatic updates are ready out of the box.");

        BackButton.Content = L("Geri", "Back");
        SkipButton.Content = _downloading ? L("İptal", "Cancel") : L("Şimdilik geç", "Skip for now");
        CloseButton.ToolTip = L("Kapat", "Close");
        System.Windows.Automation.AutomationProperties.SetName(CloseButton, L("Kapat", "Close"));
        RefreshVoiceState();
    }

    private void RefreshVoiceState()
    {
        bool installed = ChosenVoice.IsInstalled;
        if (installed)
        {
            VoiceBadge.Background = (Brush)new BrushConverter().ConvertFromString("#247CCB8B")!;
            VoiceBadgeText.Foreground = (Brush)new BrushConverter().ConvertFromString("#7CCB8B")!;
            VoiceBadgeText.Text = L("Kurulu ✓", "Installed ✓");
        }
        else
        {
            VoiceBadge.Background = (Brush)FindResource("AmberVeil");
            VoiceBadgeText.Foreground = (Brush)FindResource("Amber");
            VoiceBadgeText.Text = L("Önerilen", "Recommended");
        }
    }

    private void ShowStep(int step)
    {
        _step = step;
        SaveError.Visibility = Visibility.Collapsed;
        Step1Panel.Visibility = step == 0 ? Visibility.Visible : Visibility.Collapsed;
        Step2Panel.Visibility = step == 1 ? Visibility.Visible : Visibility.Collapsed;
        Step3Panel.Visibility = step == 2 ? Visibility.Visible : Visibility.Collapsed;

        var active = (Brush)FindResource("Amber");
        var idle = (Brush)new BrushConverter().ConvertFromString("#33FFFFFF")!;
        Dot0.Fill = step == 0 ? active : idle;
        Dot1.Fill = step == 1 ? active : idle;
        Dot2.Fill = step == 2 ? active : idle;

        BackButton.Visibility = step == 1 && !_downloading ? Visibility.Visible : Visibility.Collapsed;
        SkipButton.Visibility = step == 0 || (step == 1 && !ChosenVoice.IsInstalled) ? Visibility.Visible : Visibility.Collapsed;
        SkipButton.Content = _downloading ? L("İptal", "Cancel") : L("Şimdilik geç", "Skip for now");
        PrimaryButton.IsEnabled = !_downloading;
        PrimaryButton.Content = step switch
        {
            0 => L("Devam", "Continue"),
            1 => ChosenVoice.IsInstalled ? L("Devam", "Continue") : L("İndir (Önerilen)", "Download (Recommended)"),
            _ => L("Başla", "Start")
        };
        RefreshVoiceState();
    }

    private async void OnPrimary(object sender, RoutedEventArgs e)
    {
        if (_downloading) return;
        SaveError.Visibility = Visibility.Collapsed;
        if (_step == 0)
        {
            KeyError.Visibility = Visibility.Collapsed;
            var key = KeyBox.Password.Trim();
            if (key.Length > 0 && !KeyStore.LooksRight(key))
            {
                KeyError.Text = L("Anahtar sk-or- ile başlamalı.", "The key should start with sk-or-.");
                KeyError.Visibility = Visibility.Visible;
                return;
            }
            _pendingKey = key;
            ShowStep(1);
            return;
        }

        if (_step == 1)
        {
            if (ChosenVoice.IsInstalled)
            {
                if (await VerifyVoiceBeforeContinueAsync())
                    TryCompleteSetup();
                return;
            }
            await DownloadVoiceAsync();
            return;
        }

        CloseWithDialogResult(true);
    }

    private async Task<bool> VerifyVoiceBeforeContinueAsync()
    {
        _downloading = true;
        VoiceError.Visibility = Visibility.Collapsed;
        VoiceStatus.Visibility = Visibility.Visible;
        VoiceStatus.Text = L("Ses modeli doğrulanıyor…", "Verifying speech model…");
        PrimaryButton.IsEnabled = false;
        BackButton.Visibility = Visibility.Collapsed;
        using var cts = _downloadCts = new CancellationTokenSource();
        try
        {
            bool healthy = await ChosenVoice.VerifyAsync(cts.Token);
            _downloading = false;
            _downloadCts = null;
            if (healthy)
            {
                VoiceStatus.Visibility = Visibility.Collapsed;
                return true;
            }
            await DownloadVoiceAsync();
            return false;
        }
        catch (OperationCanceledException)
        {
            _downloading = false;
            _downloadCts = null;
            VoiceStatus.Visibility = Visibility.Collapsed;
            ShowStep(1);
            return false;
        }
    }

    private async Task DownloadVoiceAsync()
    {
        _downloading = true;
        VoiceError.Visibility = Visibility.Collapsed;
        SaveError.Visibility = Visibility.Collapsed;
        VoiceProgressTrack.Visibility = Visibility.Visible;
        VoiceStatus.Visibility = Visibility.Visible;
        VoiceStatus.Text = L("İndiriliyor…", "Downloading…");
        PrimaryButton.IsEnabled = false;
        BackButton.Visibility = Visibility.Collapsed;
        SkipButton.Visibility = Visibility.Visible;
        SkipButton.Content = L("İptal", "Cancel");

        using var cts = _downloadCts = new CancellationTokenSource();
        try
        {
            await ChosenVoice.InstallAsync(_http, mb => Dispatcher.BeginInvoke(() =>
            {
                double frac = Math.Clamp(mb / 68.0, 0, 1);
                double trackW = VoiceProgressTrack.ActualWidth > 0 ? VoiceProgressTrack.ActualWidth : 360;
                VoiceProgressFill.Width = trackW * frac;
                VoiceStatus.Text = L($"İndiriliyor… {mb:0} / 68 MB", $"Downloading… {mb:0} / 68 MB");
            }), cts.Token);
            _downloading = false;
            _downloadCts = null;
            RefreshVoiceState();
            if (!TryCompleteSetup())
            {
                PrimaryButton.IsEnabled = true;
                BackButton.Visibility = Visibility.Visible;
                SkipButton.Visibility = Visibility.Collapsed;
            }
        }
        catch (OperationCanceledException)
        {
            _downloading = false;
            _downloadCts = null;
            VoiceStatus.Text = L("Duraklatıldı (kaldığı yerden devam eder).", "Paused (will resume where it left off).");
            SkipButton.Content = L("Şimdilik geç", "Skip for now");
            ShowStep(1);
        }
        catch (Exception ex)
        {
            _downloading = false;
            _downloadCts = null;
            VoiceError.Text = L("İndirilemedi: ", "Download failed: ") + ex.Message;
            VoiceError.Visibility = Visibility.Visible;
            SkipButton.Content = L("Şimdilik geç", "Skip for now");
            ShowStep(1);
        }
    }

    private void OnBack(object sender, RoutedEventArgs e)
    {
        if (!_downloading && _step == 1) ShowStep(0);
    }

    private void OnSkip(object sender, RoutedEventArgs e)
    {
        if (_downloading) { _downloadCts?.Cancel(); return; }
        if (_step == 0) { TryDismissSetup(); return; }
        if (_step == 1) TryCompleteSetup();
    }

    private bool TryDismissSetup()
    {
        SaveError.Visibility = Visibility.Collapsed;
        var updated = Result with { SetupDone = true };
        try
        {
            _saveSettings(updated);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SaveError.Text = L("Ayarlar kaydedilemedi: ", "Could not save settings: ") + ex.Message;
            SaveError.Visibility = Visibility.Visible;
            return false;
        }
        Result = updated;
        Outcome = SetupOutcome.Skipped;
        CloseWithDialogResult(false);
        return true;
    }

    private bool TryCompleteSetup()
    {
        SaveError.Visibility = Visibility.Collapsed;
        var updated = Result with { Language = ChosenLanguage, Speech = ChosenLanguage, SetupDone = true };
        try
        {
            if (_pendingKey.Length > 0) _saveKey(_pendingKey);
            _saveSettings(updated);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SaveError.Text = L("Ayarlar kaydedilemedi: ", "Could not save settings: ") + ex.Message;
            SaveError.Visibility = Visibility.Visible;
            return false;
        }
        Result = updated;
        Outcome = SetupOutcome.Completed;
        ShowStep(2);
        return true;
    }

    private void CloseWithDialogResult(bool result)
    {
        try { DialogResult = result; }
        catch (InvalidOperationException) { Close(); }
    }

    private void OnClose(object sender, RoutedEventArgs e)
    {
        _downloadCts?.Cancel();
        Close();
    }

    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }
}
