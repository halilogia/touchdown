using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Touchdown.Speech;

namespace Touchdown.UI;

/// <summary>Modern dark first-run setup wizard for language, OpenRouter key, and the recommended offline voice model.</summary>
public partial class SetupWindow : Window
{
    private readonly HttpClient _http;
    private int _step;
    private bool _downloading;
    private CancellationTokenSource? _downloadCts;
    private bool _ready;

    public AppSettings Result { get; private set; }

    public SetupWindow(AppSettings settings, HttpClient http)
    {
        InitializeComponent();
        Result = settings;
        _http = http;
        (Texts.Language == Texts.Turkish ? TurkishChoice : EnglishChoice).IsChecked = true;
        _ready = true;
        RefreshTexts();
        ShowStep(0);
        Closing += (_, _) => _downloadCts?.Cancel();
    }

    private string ChosenLanguage => TurkishChoice.IsChecked == true ? Texts.Turkish : Texts.English;
    private SpeechModel ChosenVoice => SpeechModel.For(ChosenLanguage);

    private void OnLanguageChanged(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        Texts.Language = ChosenLanguage;
        RefreshTexts();
        ShowStep(_step);
    }

    private void RefreshTexts()
    {
        Title = T("Touchdown Kurulumu", "Touchdown Setup");
        WelcomeTitle.Text = T("Touchdown'a hoş geldin", "Welcome to Touchdown");
        WelcomeSub.Text = T("Bir dakikada hazır: dilini seç, OpenRouter anahtarını gir ve çevrimdışı ses modelini kur.", "Ready in a minute: pick your language, add your OpenRouter key, and set up offline speech.");
        LanguageLabel.Text = T("Dil", "Language");
        KeyLabel.Text = T("OpenRouter API anahtarı (sk-or-...)", "OpenRouter API key (sk-or-...)");
        KeySavedText.Text = T("Kayıtlı ✓", "Saved ✓");
        KeySavedBadge.Visibility = KeyStore.Load() is not null ? Visibility.Visible : Visibility.Collapsed;

        VoiceTitle.Text = T("Çevrimdışı ses modeli", "Offline speech model");
        VoiceSub.Text = T("Konuşarak görev vermek ve çalışırken sesle yönlendirmek için önerilir. Yalnız bir kez iner, güncellemelerde silinmez.", "Recommended for speaking tasks and steering while Touchdown works. Downloads once and stays across updates.");
        VoiceCardTitle.Text = ChosenLanguage == Texts.Turkish ? T("Türkçe ses modeli (68 MB)", "Turkish speech model (68 MB)") : T("İngilizce ses modeli (68 MB)", "English speech model (68 MB)");
        VoiceCardDesc.Text = T("Sesin bu bilgisayarda yazıya çevrilir, hiçbir sunucuya gönderilmez. Yarım kalırsa kaldığı yerden devam eder.", "Your voice is transcribed locally on this PC and never sent to any server. Resumes automatically if interrupted.");

        ReadyTitle.Text = T("Hazırsın!", "You're ready!");
        ReadySub.Text = T("Touchdown ekranın üstünde ince bir çubuk ve sistem tepsisinde simge olarak çalışır.", "Touchdown sits as a slim floating bar at the top of your screen and in the system tray.");
        ReadyTip1.Text = T("• Kısayol: Ctrl+Alt+Boşluk ile çubuğu açıp konuşabilirsin.", "• Shortcut: press Ctrl+Alt+Space to open the bar and speak.");
        ReadyTip2.Text = T("• Çalışırken de sesle yön verebilir veya Esc'ye iki kez basarak durdurabilirsin.", "• You can steer by voice while it works, or press Esc twice to stop.");
        ReadyTip3.Text = T("• Çoklu monitör ve otomatik güncellemeler varsayılan olarak açık.", "• Multi-monitor tracking and automatic updates are ready out of the box.");

        BackButton.Content = T("Geri", "Back");
        SkipButton.Content = T("Şimdilik geç", "Skip for now");
        RefreshVoiceState();
    }

    private void RefreshVoiceState()
    {
        bool installed = ChosenVoice.IsInstalled;
        if (installed)
        {
            VoiceBadge.Background = (Brush)new BrushConverter().ConvertFromString("#247CCB8B")!;
            VoiceBadgeText.Foreground = (Brush)new BrushConverter().ConvertFromString("#7CCB8B")!;
            VoiceBadgeText.Text = T("Kurulu ✓", "Installed ✓");
        }
        else
        {
            VoiceBadge.Background = (Brush)FindResource("AmberVeil");
            VoiceBadgeText.Foreground = (Brush)FindResource("Amber");
            VoiceBadgeText.Text = T("Önerilen", "Recommended");
        }
    }

    private void ShowStep(int step)
    {
        _step = step;
        Step1Panel.Visibility = step == 0 ? Visibility.Visible : Visibility.Collapsed;
        Step2Panel.Visibility = step == 1 ? Visibility.Visible : Visibility.Collapsed;
        Step3Panel.Visibility = step == 2 ? Visibility.Visible : Visibility.Collapsed;

        var active = (Brush)FindResource("Amber");
        var idle = (Brush)new BrushConverter().ConvertFromString("#33FFFFFF")!;
        Dot0.Fill = step == 0 ? active : idle;
        Dot1.Fill = step == 1 ? active : idle;
        Dot2.Fill = step == 2 ? active : idle;

        BackButton.Visibility = step > 0 && !_downloading ? Visibility.Visible : Visibility.Collapsed;
        SkipButton.Visibility = step == 1 && !ChosenVoice.IsInstalled ? Visibility.Visible : Visibility.Collapsed;
        PrimaryButton.IsEnabled = !_downloading;
        PrimaryButton.Content = step switch
        {
            0 => T("Devam", "Continue"),
            1 => ChosenVoice.IsInstalled ? T("Devam", "Continue") : T("İndir (Önerilen)", "Download (Recommended)"),
            _ => T("Başla", "Start")
        };
        RefreshVoiceState();
    }

    private async void OnPrimary(object sender, RoutedEventArgs e)
    {
        if (_downloading) return;
        if (_step == 0)
        {
            KeyError.Visibility = Visibility.Collapsed;
            var key = KeyBox.Password.Trim();
            if (key.Length > 0)
            {
                if (!KeyStore.LooksRight(key))
                {
                    KeyError.Text = T("Anahtar sk-or- ile başlamalı.", "The key should start with sk-or-.");
                    KeyError.Visibility = Visibility.Visible;
                    return;
                }
                try { KeyStore.Save(key); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    KeyError.Text = T("Kaydedilemedi: ", "Could not save: ") + ex.Message;
                    KeyError.Visibility = Visibility.Visible;
                    return;
                }
                KeySavedBadge.Visibility = Visibility.Visible;
            }
            ShowStep(1);
            return;
        }

        if (_step == 1)
        {
            if (ChosenVoice.IsInstalled) { ShowStep(2); return; }
            await DownloadVoiceAsync();
            return;
        }

        FinishSetup();
    }

    private async Task DownloadVoiceAsync()
    {
        _downloading = true;
        VoiceError.Visibility = Visibility.Collapsed;
        VoiceProgressTrack.Visibility = Visibility.Visible;
        VoiceStatus.Visibility = Visibility.Visible;
        VoiceStatus.Text = T("İndiriliyor…", "Downloading…");
        PrimaryButton.IsEnabled = false;
        BackButton.Visibility = Visibility.Collapsed;
        SkipButton.Content = T("İptal", "Cancel");

        using var cts = _downloadCts = new CancellationTokenSource();
        try
        {
            await ChosenVoice.InstallAsync(_http, mb => Dispatcher.BeginInvoke(() =>
            {
                double frac = Math.Clamp(mb / 68.0, 0, 1);
                double trackW = VoiceProgressTrack.ActualWidth > 0 ? VoiceProgressTrack.ActualWidth : 360;
                VoiceProgressFill.Width = trackW * frac;
                VoiceStatus.Text = T($"İndiriliyor… {mb:0} / 68 MB", $"Downloading… {mb:0} / 68 MB");
            }), cts.Token);
            _downloading = false;
            _downloadCts = null;
            RefreshVoiceState();
            ShowStep(2);
        }
        catch (OperationCanceledException)
        {
            _downloading = false;
            _downloadCts = null;
            VoiceStatus.Text = T("Duraklatıldı (kaldığı yerden devam eder).", "Paused (will resume where it left off).");
            SkipButton.Content = T("Şimdilik geç", "Skip for now");
            ShowStep(1);
        }
        catch (Exception ex)
        {
            _downloading = false;
            _downloadCts = null;
            VoiceError.Text = T("İndirilemedi: ", "Download failed: ") + ex.Message;
            VoiceError.Visibility = Visibility.Visible;
            SkipButton.Content = T("Şimdilik geç", "Skip for now");
            ShowStep(1);
        }
    }

    private void OnBack(object sender, RoutedEventArgs e)
    {
        if (!_downloading && _step > 0) ShowStep(_step - 1);
    }

    private void OnSkip(object sender, RoutedEventArgs e)
    {
        if (_downloading) { _downloadCts?.Cancel(); return; }
        ShowStep(2);
    }

    private void FinishSetup()
    {
        var updated = Result with { Language = ChosenLanguage, Speech = ChosenLanguage, SetupDone = true };
        try { updated.Save(); } catch (Exception) { }
        Result = updated;
        DialogResult = true;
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
