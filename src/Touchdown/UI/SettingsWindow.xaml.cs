using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Touchdown.Speech;

namespace Touchdown.UI;

/// <summary>Edits the settings. <see cref="Result"/> holds them after Save; closing any other way changes nothing.</summary>
public partial class SettingsWindow : Window
{
    private static readonly (string Id, string Name, string Turkish, string English)[] Models =
    [
        ("anthropic/claude-haiku-5.5", "Haiku 5.5", "Günlük işler için, ucuz", "For everyday tasks, cheap"),
        ("openai/gpt-6.1-terra", "GPT-6.1 Terra", "Oyunlar için, daha pahalı", "For games, costs more"),
        ("deepseek/deepseek-v4.1-flash-1214", "DeepSeek V4.1", "Çok ucuz, oyunlarda zayıf", "Very cheap, weak in games"),
        ("meta/muse-ember-1.1", "Muse Ember 1.1", "Ucuz, oyunlarda Haiku gibi", "Cheap, like Haiku in games")
    ];

    private readonly Func<string, bool> _setShortcut;
    private readonly Action? _onForget;
    public AppSettings Result { get; private set; }

    /// <param name="setShortcut">Tries to take a shortcut and tells whether it was free.</param>
    public SettingsWindow(AppSettings settings, Func<string, bool> setShortcut, string problem = "", Action? onForget = null)
    {
        InitializeComponent();
        Result = settings;
        _setShortcut = setShortcut;
        _onForget = onForget;
        ShowTexts();
        ModelBox.Text = settings.Model;
        BudgetBox.Text = settings.Budget.ToString("0.00", Culture);
        PicturesBox.IsChecked = settings.KeepPictures;
        QuickBox.IsChecked = settings.QuickSteps;
        FastCaptureBox.IsChecked = settings.FastCapture;
        (Texts.Language == Texts.Turkish ? TurkishChoice : EnglishChoice).IsChecked = true;
        ((settings.Speech ?? Texts.Language) == Texts.Turkish ? SpeakTurkish : SpeakEnglish).IsChecked = true;
        (settings.Shortcut == AppSettings.SkydiveShortcut ? SkydiveShortcut : OwnShortcut).IsChecked = true;
        (settings.Speed switch { ActionSpeed.Deliberate => DeliberateChoice, ActionSpeed.Fast => FastChoice, _ => BalancedChoice }).IsChecked = true;
        PopulateMonitors(settings.Monitor);
        PauseOnTouchBox.IsChecked = settings.PauseOnTouch;
        InstructionsBox.Text = settings.Instructions;
        MemoryBox.IsChecked = settings.Memory;
        ForgetButton.IsEnabled = File.Exists(TaskMemory.DefaultFile);
        // A problem on opening is always about the key.
        (problem.Length > 0 ? ModelSection : GeneralSection).IsChecked = true;
        Problem.Text = problem;
        if (problem.Length > 0) Loaded += (_, _) => KeyBox.Focus();
    }

    private void ShowTexts()
    {
        Title = Heading.Text = T("Ayarlar", "Settings");
        GeneralSection.Content = T("Genel", "General");
        PersonalSection.Content = T("Kişisel", "Personal");
        SpeechSection.Content = T("Ses", "Speech");
        PrivacySection.Content = T("Gizlilik", "Privacy");
        LanguageLabel.Text = T("Dil", "Language");
        ShortcutLabel.Text = T("Kısayol (çubuğu açar ve dinlemeye başlar)", "Shortcut (opens the bar and starts listening)");
        OwnShortcut.Content = T("Ctrl+Alt+Boşluk", "Ctrl+Alt+Space");
        SkydiveShortcut.Content = T("Ctrl+Shift+Boşluk (Skydive ile aynı)", "Ctrl+Shift+Space (same as Skydive)");
        SpeedLabel.Text = T("Fare ve yazma hızı", "Mouse and typing speed");
        DeliberateChoice.Content = T("Yavaş", "Deliberate");
        BalancedChoice.Content = T("Dengeli", "Balanced");
        FastChoice.Content = T("Hızlı", "Fast");
        MonitorLabel.Text = T("Çalışılacak ekran", "Screen to work on");
        PauseOnTouchBox.Content = T("Fare veya klavyeye dokununca durakla", "Pause when I touch the mouse or keyboard");
        InstructionsLabel.Text = T("Her işte uyulacak isteklerin, örneğin \"E-posta için Gmail kullan\"", "What you want in every task, such as \"Use Gmail for email\"");
        MemoryBox.Content = T("Önceki işleri, öğrendiği bilgileri ve düğmeleri hatırla", "Remember earlier tasks, learned facts and what buttons do");
        ShowMemorySummary();
        ForgetButton.Content = T("Hepsini unut", "Forget everything");
        AutomationProperties.SetName(InstructionsBox, InstructionsLabel.Text);
        KeyLabel.Text = KeyStore.Load() is null ? T("OpenRouter anahtarı", "OpenRouter key") : T("OpenRouter anahtarı (kayıtlı; değiştirmek için yenisini yapıştır)", "OpenRouter key (saved; paste a new one to change it)");
        ModelLabel.Text = T("Seçili model; başka bir OpenRouter modelinin adını da yazabilirsin", "Chosen model; you can also type the name of another OpenRouter model");
        BudgetLabel.Text = T("İş başına en fazla (dolar)", "Most per task (dollars)");
        QuickBox.Content = T("Kolay adımlarda düşünmeden ilerle (daha hızlı, yalnız Haiku)", "Do easy steps without thinking (faster, Haiku only)");
        FastCaptureBox.Content = T("Hızlı yakalama modu (1024 px ekran, daha kısa bekleme — oyunlar için)", "Fast capture mode (1024 px image, shorter waits — ideal for games)");
        SpeechLabel.Text = T("Hangi dilde konuşacaksın?", "Which language will you speak?");
        SpeechText.Text = T("Sesin bu bilgisayarda yazıya çevrilir. Seçtiğin dilin dosyası (68 MB) ilk kullanımda bir kez iner.\n\nTürkçe: ", "Your speech is turned into text on this PC. The file of a language (68 MB) is downloaded once, when you first use it.\n\nTurkish: ")
            + SpeechModel.Turkish.Credit + T("\nİngilizce: ", "\nEnglish: ") + SpeechModel.English.Credit;
        PrivacyText.Text = T(
            "Çalışırken seçili ekranın görüntüsü OpenRouter üzerinden modele gider. Dinlerken ses kaydı saklanmaz ve hiçbir yere gönderilmez; modele yalnız çıkan yazı gider.",
            "While working, pictures of the selected screen go to the model through OpenRouter. Sound is not kept and not sent anywhere; only the resulting text goes to the model.");
        PicturesBox.Content = T("Her adımın ekran görüntüsünü bu bilgisayarda sakla", "Keep a screenshot of every step on this PC");
        SaveButton.Content = T("Kaydet", "Save");
        CancelButton.Content = T("Vazgeç", "Cancel");
        AutomationProperties.SetName(KeyBox, T("OpenRouter anahtarı", "OpenRouter key"));
        AutomationProperties.SetName(ModelBox, "Model");
        AutomationProperties.SetName(BudgetBox, BudgetLabel.Text);

        foreach (var (id, name, turkish, english) in Models)
        {
            var content = new StackPanel();
            content.Children.Add(new TextBlock { Text = name, FontWeight = FontWeights.SemiBold });
            content.Children.Add(new TextBlock { Text = T(turkish, english), FontSize = 12, Foreground = (System.Windows.Media.Brush)FindResource("Quiet") });
            var card = new RadioButton { GroupName = "Model", Tag = id, Content = content, Margin = new Thickness(4, 0, 4, 8), Style = (Style)FindResource("Card") };
            AutomationProperties.SetName(card, name);
            card.Click += (_, _) => ModelBox.Text = id;
            Cards.Children.Add(card);
        }
    }

    private void PopulateMonitors(string? savedMonitor)
    {
        MonitorChoices.Children.Clear();
        var pillStyle = (Style)FindResource("Pill");
        var options = new List<(string Tag, string Label)>
        {
            (AppSettings.ActiveMonitor, T("Aktif ekran", "Active screen"))
        };
        foreach (var m in Monitors.All())
        {
            var main = m.Primary ? T(" · Ana", " · Main") : "";
            options.Add((m.DeviceName, T($"{m.Index}. ekran ({m.Bounds.Width}×{m.Bounds.Height}{main})", $"Screen {m.Index} ({m.Bounds.Width}×{m.Bounds.Height}{main})")));
        }

        string selected = string.IsNullOrWhiteSpace(savedMonitor) ? AppSettings.ActiveMonitor : savedMonitor;
        RadioButton? matched = null;
        foreach (var (tag, label) in options)
        {
            var rb = new RadioButton { GroupName = "Monitor", Tag = tag, Content = label, Style = pillStyle, Margin = new Thickness(0, 0, 8, 8) };
            if (tag.Equals(selected, StringComparison.OrdinalIgnoreCase)) matched = rb;
            MonitorChoices.Children.Add(rb);
        }
        (matched ?? (RadioButton)MonitorChoices.Children[0]).IsChecked = true;
    }

    private string SelectedMonitor() =>
        MonitorChoices.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true)?.Tag as string ?? AppSettings.ActiveMonitor;

    private void OnModelTyped(object sender, TextChangedEventArgs e)
    {
        foreach (RadioButton card in Cards.Children) card.IsChecked = (string)card.Tag == ModelBox.Text.Trim();
    }

    private void OnSection(object sender, RoutedEventArgs e)
    {
        foreach (var (section, panel) in new[] { (GeneralSection, GeneralPanel), (PersonalSection, PersonalPanel), (ModelSection, ModelPanel), (SpeechSection, SpeechPanel), (PrivacySection, PrivacyPanel) })
            panel.Visibility = section == sender ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowMemorySummary()
    {
        var (facts, tasks, programs) = new TaskMemory(TaskMemory.DefaultFile).Counts();
        var summary = T(
            "Öğrenilen tercihler ve bilgiler, son oturum notları, son 12 iş ve düğmeler bu bilgisayarda saklanır; programı kapatsan bile sonraki açılışta hatırlanır.",
            "Learned preferences and facts, the last session's notes, the last 12 tasks and buttons are kept on this PC and remembered even after closing.");
        if (facts + tasks + programs > 0)
            summary += T($"\nKayıtlı: {facts} bilgi, {tasks} iş, {programs} program.", $"\nSaved: {facts} facts, {tasks} tasks, {programs} programs.");
        MemoryText.Text = summary;
    }

    private void OnForget(object sender, RoutedEventArgs e)
    {
        try { new TaskMemory(TaskMemory.DefaultFile).Forget(); _onForget?.Invoke(); ForgetButton.IsEnabled = false; ShowMemorySummary(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Problem.Text = T("Silinemedi: ", "Could not delete: ") + error.Message; }
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        var key = KeyBox.Password.Trim();
        if (key.Length > 0 && !KeyStore.LooksRight(key)) { Show(ModelSection, T("Bu bir OpenRouter anahtarına benzemiyor; sk-or- ile başlamalı.", "This does not look like an OpenRouter key; it should start with sk-or-.")); return; }
        if (!ModelBox.Text.Contains('/')) { Show(ModelSection, T("Model adı anthropic/claude-haiku-5.5 biçiminde olmalı.", "The model name must look like anthropic/claude-haiku-5.5.")); return; }
        if (!double.TryParse(BudgetBox.Text.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var budget) || budget is <= 0 or > 20)
        { Show(ModelSection, T("Dolar sınırı 0 ile 20 arasında bir sayı olmalı, örneğin 0,50.", "The dollar limit must be a number between 0 and 20, for example 0.50.")); return; }

        var shortcut = SkydiveShortcut.IsChecked == true ? AppSettings.SkydiveShortcut : AppSettings.OwnShortcut;
        if (!_setShortcut(shortcut))
        {
            _setShortcut(Result.Shortcut);
            Show(GeneralSection, T("Bu kısayolu başka bir program kullanıyor. Skydive açıksa kapat ya da diğerini seç.", "Another program uses this shortcut. Close Skydive if it is open, or choose the other one."));
            return;
        }

        var chosen = Result with
        {
            Model = ModelBox.Text.Trim(), Budget = budget, KeepPictures = PicturesBox.IsChecked == true, QuickSteps = QuickBox.IsChecked == true, FastCapture = FastCaptureBox.IsChecked == true, Shortcut = shortcut,
            Speed = DeliberateChoice.IsChecked == true ? ActionSpeed.Deliberate : FastChoice.IsChecked == true ? ActionSpeed.Fast : ActionSpeed.Balanced,
            Instructions = InstructionsBox.Text.Trim(), Memory = MemoryBox.IsChecked == true, PauseOnTouch = PauseOnTouchBox.IsChecked == true,
            Monitor = SelectedMonitor(),
            Language = TurkishChoice.IsChecked == true ? Texts.Turkish : Texts.English, Speech = SpeakTurkish.IsChecked == true ? Texts.Turkish : Texts.English
        };
        try
        {
            if (key.Length > 0) KeyStore.Save(key);
            chosen.Save();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Problem.Text = T("Kaydedilemedi: ", "Could not save: ") + error.Message; return; }
        Result = chosen;
        DialogResult = true;
    }

    private void Show(RadioButton section, string problem)
    {
        section.IsChecked = true;
        Problem.Text = problem;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();
    private void OnDrag(object sender, MouseButtonEventArgs e) { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); }
}
