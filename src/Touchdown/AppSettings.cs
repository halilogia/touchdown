using System.Text.Json;

namespace Touchdown;

/// <summary>Choices kept between starts. The key is not here; see <see cref="KeyStore"/>.</summary>
public sealed record AppSettings(string Model = "anthropic/claude-haiku-5.5", double Budget = 0.50, bool KeepPictures = false, string Shortcut = AppSettings.OwnShortcut, string? Language = null, string? Speech = null, bool QuickSteps = true,
    ActionSpeed Speed = ActionSpeed.Balanced, string Instructions = "", bool Memory = true, bool PauseOnTouch = false, string Monitor = AppSettings.ActiveMonitor, bool SetupDone = false, bool FastCapture = false,
    string Provider = AppSettings.OpenRouterProvider, double DailyBudget = SpendingGuard.DefaultDailyLimitUsd, bool PrivacyShield = true, bool BorrowPointer = true, bool StreamActions = true)
{
    public const string OwnShortcut = "Ctrl+Alt+Space", SkydiveShortcut = "Ctrl+Shift+Space";
    public const string ActiveMonitor = "active", PrimaryMonitor = "primary";
    public const string OpenRouterProvider = "openrouter", ChatGptProvider = "chatgpt";

    private static string File => Path.Combine(KeyStore.Folder, "settings.json");

    public static AppSettings Load()
    {
        try { return JsonSerializer.Deserialize<AppSettings>(System.IO.File.ReadAllText(File)) ?? new(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }

    public void Save()
    {
        Directory.CreateDirectory(KeyStore.Folder);
        var tmp = File + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            System.IO.File.WriteAllText(tmp, JsonSerializer.Serialize(this));
            System.IO.File.Move(tmp, File, true);
        }
        catch
        {
            try { if (System.IO.File.Exists(tmp)) System.IO.File.Delete(tmp); } catch (IOException) { }
            throw;
        }
    }
}
