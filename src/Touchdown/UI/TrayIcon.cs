using System.Drawing;
using Forms = System.Windows.Forms;

namespace Touchdown.UI;

/// <summary>Notification area ("hidden icons") tray icon and menu so Touchdown stays reachable even when minimized.</summary>
internal sealed class TrayIcon : IDisposable
{
    private readonly Icon _icon;
    private readonly Forms.ContextMenuStrip _menu = new();
    private readonly Forms.ToolStripMenuItem _versionItem, _toggleItem, _updateItem, _settingsItem, _closeItem;
    private readonly Forms.NotifyIcon _notify;
    private bool _working;

    public TrayIcon(Action onOpen, Action onToggle, Action onUpdate, Action onSettings, Action onClose)
    {
        _icon = LoadIcon();
        _versionItem = new Forms.ToolStripMenuItem($"Touchdown v{AppUpdater.CurrentVersion}") { Enabled = false };
        _toggleItem = new Forms.ToolStripMenuItem("", null, (_, _) => onToggle());
        _updateItem = new Forms.ToolStripMenuItem("", null, (_, _) => onUpdate());
        _settingsItem = new Forms.ToolStripMenuItem("", null, (_, _) => onSettings());
        _closeItem = new Forms.ToolStripMenuItem("", null, (_, _) => onClose());
        _menu.Items.AddRange([_versionItem, new Forms.ToolStripSeparator(), _toggleItem, _updateItem, _settingsItem, new Forms.ToolStripSeparator(), _closeItem]);

        _notify = new Forms.NotifyIcon { Icon = _icon, ContextMenuStrip = _menu, Text = "Touchdown", Visible = true };
        _notify.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) onOpen(); };
        _notify.DoubleClick += (_, _) => onOpen();
        UpdateTexts(null);
    }

    public void UpdateTexts(string? updateVersion)
    {
        _toggleItem.Text = T("Göster / Gizle", "Show / Hide");
        _updateItem.Text = updateVersion is not null
            ? T($"Güncelle (v{updateVersion})", $"Update (v{updateVersion})")
            : T("Güncelleme denetle", "Check for updates");
        _settingsItem.Text = T("Ayarlar", "Settings");
        _closeItem.Text = T("Kapat", "Close");
        UpdateTooltip();
    }

    public void SetWorking(bool working)
    {
        _working = working;
        _settingsItem.Enabled = !working;
        UpdateTooltip();
    }

    private void UpdateTooltip() =>
        _notify.Text = FitTooltip(_working
            ? T($"Touchdown v{AppUpdater.CurrentVersion} — Çalışıyor", $"Touchdown v{AppUpdater.CurrentVersion} — Working")
            : $"Touchdown v{AppUpdater.CurrentVersion}");

    internal static string FitTooltip(string text) => text.Length <= 63 ? text : text[..62] + "…";

    private static Icon LoadIcon()
    {
        try
        {
            if (System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Touchdown;component/touchdown.ico")) is { } resource)
                using (resource.Stream) return new Icon(resource.Stream);
        }
        catch (Exception) { }
        try
        {
            if (Environment.ProcessPath is { } path && Icon.ExtractAssociatedIcon(path) is { } icon) return icon;
        }
        catch (Exception) { }
        return (Icon)SystemIcons.Application.Clone();
    }

    public void Dispose()
    {
        _notify.Visible = false;
        _notify.Dispose();
        _menu.Dispose();
        _icon.Dispose();
    }
}
