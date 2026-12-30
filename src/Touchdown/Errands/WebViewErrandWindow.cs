using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Wpf = System.Windows;
using WpfControls = System.Windows.Controls;
using WpfInterop = System.Windows.Interop;
using WpfMedia = System.Windows.Media;
using WpfThreading = System.Windows.Threading;

namespace Touchdown.Errands;

/// <summary>
/// Compact corner WPF window hosting an isolated WebView2 browser for a single background errand.
/// Hidden from screenshots via <see cref="Native.HideFromScreenshots"/> and keeps user data under <see cref="KeyStore.Folder"/>.
/// </summary>
public sealed class WebViewErrandWindow : Wpf.Window, IErrandPage
{
    public const double ExpandedWidth = 420;
    public const double ExpandedHeight = 520;
    private const double TitleBarHeight = 40;

    private static readonly WpfMedia.Color PanelColor = WpfMedia.Color.FromArgb(0xF7, 0x15, 0x17, 0x1B);
    private static readonly WpfMedia.Color LineColor = WpfMedia.Color.FromArgb(0x2B, 0xFF, 0xFF, 0xFF);
    private static readonly WpfMedia.Color InkColor = WpfMedia.Color.FromRgb(0xF3, 0xF1, 0xEC);
    private static readonly WpfMedia.Color QuietColor = WpfMedia.Color.FromRgb(0xA9, 0xA6, 0x9E);
    private static readonly WpfMedia.Color FieldColor = WpfMedia.Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF);
    private static readonly WpfMedia.Color AmberColor = WpfMedia.Color.FromRgb(0xF2, 0xB8, 0x4B);

    private readonly WpfControls.RowDefinition _bodyRow;
    private readonly WpfControls.Button _toggleButton;
    private readonly WebView2 _webView;
    private readonly Task _initTask;
    private TaskCompletionSource<bool>? _navWaiter;
    private volatile string? _currentUrl;
    private volatile bool _disposed;
    private bool _bodyVisible = true;

    public event Action? StopRequested;

    public WebViewErrandWindow(string taskName)
    {
        EnsureRuntimeAvailable();

        Title = string.IsNullOrWhiteSpace(taskName) ? T("Arka plan görevi", "Background task") : taskName;
        Width = ExpandedWidth;
        Height = ExpandedHeight;
        WindowStyle = Wpf.WindowStyle.None;
        ResizeMode = Wpf.ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = WpfMedia.Brushes.Transparent;
        Topmost = true;
        ShowActivated = false;
        ShowInTaskbar = false;
        FontFamily = new WpfMedia.FontFamily("Segoe UI Variable Text, Segoe UI");
        FontSize = 13;

        var workArea = Wpf.SystemParameters.WorkArea;
        Left = Math.Max(workArea.Left, workArea.Right - ExpandedWidth - 16);
        Top = Math.Max(workArea.Top, workArea.Bottom - ExpandedHeight - 16);

        var root = new WpfControls.Border
        {
            Background = new WpfMedia.SolidColorBrush(PanelColor),
            BorderBrush = new WpfMedia.SolidColorBrush(LineColor),
            BorderThickness = new Wpf.Thickness(1),
            CornerRadius = new Wpf.CornerRadius(14),
            ClipToBounds = true
        };

        var grid = new WpfControls.Grid();
        grid.RowDefinitions.Add(new WpfControls.RowDefinition { Height = new Wpf.GridLength(TitleBarHeight) });
        _bodyRow = new WpfControls.RowDefinition { Height = new Wpf.GridLength(1, Wpf.GridUnitType.Star) };
        grid.RowDefinitions.Add(_bodyRow);

        var titleBar = new WpfControls.Border
        {
            Padding = new Wpf.Thickness(12, 0, 8, 0),
            BorderBrush = new WpfMedia.SolidColorBrush(LineColor),
            BorderThickness = new Wpf.Thickness(0, 0, 0, 1),
            Background = new WpfMedia.SolidColorBrush(PanelColor)
        };
        titleBar.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == Wpf.Input.MouseButtonState.Pressed)
                DragMove();
        };

        var barDock = new WpfControls.DockPanel { LastChildFill = true };

        var stopButton = MakeBarButton(T("Durdur", "Stop"), AmberColor);
        stopButton.Margin = new Wpf.Thickness(6, 0, 0, 0);
        stopButton.Click += (_, _) => StopRequested?.Invoke();
        WpfControls.DockPanel.SetDock(stopButton, WpfControls.Dock.Right);

        _toggleButton = MakeBarButton(T("Gizle", "Hide"), QuietColor);
        _toggleButton.Click += (_, _) => ToggleBody();
        WpfControls.DockPanel.SetDock(_toggleButton, WpfControls.Dock.Right);

        var nameText = new WpfControls.TextBlock
        {
            Text = Title,
            Foreground = new WpfMedia.SolidColorBrush(InkColor),
            FontWeight = Wpf.FontWeights.SemiBold,
            VerticalAlignment = Wpf.VerticalAlignment.Center,
            TextTrimming = Wpf.TextTrimming.CharacterEllipsis
        };

        barDock.Children.Add(stopButton);
        barDock.Children.Add(_toggleButton);
        barDock.Children.Add(nameText);
        titleBar.Child = barDock;
        WpfControls.Grid.SetRow(titleBar, 0);
        grid.Children.Add(titleBar);

        _webView = new WebView2();
        WpfControls.Grid.SetRow(_webView, 1);
        grid.Children.Add(_webView);

        root.Child = grid;
        Content = root;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WpfInterop.WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
                Native.HideFromScreenshots(hwnd);
        };

        _initTask = InitializeWebViewAsync();
        Show();
    }

    public string? Url => _currentUrl;

    /// <summary>
    /// Verifies that the Microsoft Edge WebView2 Runtime is installed before creating an errand window.
    /// Throws a localized <see cref="InvalidOperationException"/> when missing.
    /// </summary>
    public static void EnsureRuntimeAvailable()
    {
        try
        {
            string version = CoreWebView2Environment.GetAvailableBrowserVersionString(null);
            if (string.IsNullOrWhiteSpace(version))
                throw new InvalidOperationException(MissingRuntimeMessage());
        }
        catch (WebView2RuntimeNotFoundException ex)
        {
            throw new InvalidOperationException(MissingRuntimeMessage(), ex);
        }
    }

    private static string MissingRuntimeMessage() =>
        T(
            "WebView2 çalışma zamanı bulunamadı. Arka plan görevleri için Microsoft Edge WebView2 Runtime kurulmalıdır.",
            "WebView2 Runtime was not found. Install Microsoft Edge WebView2 Runtime to run background tasks.");

    private static WpfControls.Button MakeBarButton(string text, WpfMedia.Color foreground) => new()
    {
        Content = text,
        Foreground = new WpfMedia.SolidColorBrush(foreground),
        Background = new WpfMedia.SolidColorBrush(FieldColor),
        BorderThickness = new Wpf.Thickness(0),
        Padding = new Wpf.Thickness(10, 4, 10, 4),
        VerticalAlignment = Wpf.VerticalAlignment.Center,
        Cursor = Wpf.Input.Cursors.Hand,
        FontSize = 12
    };

    private void ToggleBody()
    {
        _bodyVisible = !_bodyVisible;
        if (_bodyVisible)
        {
            _webView.Visibility = Wpf.Visibility.Visible;
            _bodyRow.Height = new Wpf.GridLength(1, Wpf.GridUnitType.Star);
            Height = ExpandedHeight;
            _toggleButton.Content = T("Gizle", "Hide");
        }
        else
        {
            _webView.Visibility = Wpf.Visibility.Collapsed;
            _bodyRow.Height = new Wpf.GridLength(0);
            Height = TitleBarHeight + 2;
            _toggleButton.Content = T("Göster", "Show");
        }
    }

    private async Task InitializeWebViewAsync()
    {
        try
        {
            string userDataFolder = Path.Combine(KeyStore.Folder, "webview2");
            Directory.CreateDirectory(userDataFolder);

            var options = new CoreWebView2EnvironmentOptions
            {
                AllowSingleSignOnUsingOSPrimaryAccount = false,
                AreBrowserExtensionsEnabled = false
            };

            var environment = await CoreWebView2Environment.CreateAsync(null, userDataFolder, options);
            await _webView.EnsureCoreWebView2Async(environment);

            var core = _webView.CoreWebView2;
            var settings = core.Settings;
            settings.AreHostObjectsAllowed = false;
            settings.AreDevToolsEnabled = false;
            settings.AreDefaultContextMenusEnabled = false;
            settings.AreDefaultScriptDialogsEnabled = false;
            settings.IsGeneralAutofillEnabled = false;
            settings.IsPasswordAutosaveEnabled = false;
            settings.IsStatusBarEnabled = false;
            settings.IsSwipeNavigationEnabled = false;
            _webView.AllowExternalDrop = false;

            core.PermissionRequested += (_, e) =>
            {
                e.State = CoreWebView2PermissionState.Deny;
                e.Handled = true;
                e.SavesInProfile = false;
            };
            core.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
            core.DownloadStarting += (_, e) =>
            {
                e.Cancel = true;
                e.Handled = true;
            };
            core.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) && ErrandRules.RefuseUrl(uri) is null)
                    core.Navigate(uri.AbsoluteUri);
            };
            core.NavigationStarting += (_, e) =>
            {
                if (e.Uri == "about:blank") return;
                if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) || ErrandRules.RefuseUrl(uri) is not null)
                {
                    e.Cancel = true;
                    _navWaiter?.TrySetResult(false);
                }
            };
            core.SourceChanged += (_, _) => _currentUrl = core.Source;
            core.NavigationCompleted += (_, e) =>
            {
                _currentUrl = core.Source;
                _navWaiter?.TrySetResult(e.IsSuccess);
            };

            await core.AddScriptToExecuteOnDocumentCreatedAsync(ErrandPageScript.Source);
        }
        catch (WebView2RuntimeNotFoundException ex)
        {
            throw new InvalidOperationException(MissingRuntimeMessage(), ex);
        }
    }

    public async Task NavigateAsync(string url, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            throw new InvalidOperationException(T("Geçersiz adres.", "Invalid URL."));

        if (ErrandRules.RefuseUrl(uri) is { } refused)
            throw new InvalidOperationException(refused);

        await OnUiAsync(async () =>
        {
            ThrowIfDisposed();
            await _initTask;
            var waiter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _navWaiter = waiter;
            try
            {
                _webView.CoreWebView2.Navigate(uri.AbsoluteUri);
                using var reg = ct.Register(() => waiter.TrySetCanceled(ct));
                await waiter.Task.WaitAsync(TimeSpan.FromSeconds(25), ct);
            }
            finally
            {
                Interlocked.CompareExchange(ref _navWaiter, null, waiter);
            }
        }).ConfigureAwait(false);
    }

    public async Task<ErrandSnapshot> SnapshotAsync(CancellationToken ct)
    {
        string raw = await ExecuteScriptAsync("window.__tdErrand ? window.__tdErrand.snapshot() : null", ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(raw);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            return new ErrandSnapshot(_currentUrl ?? string.Empty, string.Empty, string.Empty, []);

        string url = GetString(root, "url") ?? _currentUrl ?? string.Empty;
        string title = GetString(root, "title") ?? string.Empty;
        string text = GetString(root, "text") ?? string.Empty;
        var controls = new List<ErrandControl>();

        if (root.TryGetProperty("controls", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in arr.EnumerateArray())
            {
                if (!item.TryGetProperty("id", out var idEl) || !idEl.TryGetInt32(out int id))
                    continue;
                controls.Add(new ErrandControl(
                    id,
                    GetString(item, "role") ?? "button",
                    GetString(item, "label") ?? string.Empty,
                    GetString(item, "tag"),
                    GetString(item, "type"),
                    GetString(item, "value"),
                    GetString(item, "href"),
                    item.TryGetProperty("disabled", out var dis) && dis.ValueKind == JsonValueKind.True));
            }
        }

        return new ErrandSnapshot(url, title, text, controls);
    }

    public async Task ClickAsync(int id, CancellationToken ct) =>
        EnsureActionOk(await ExecuteScriptAsync($"window.__tdErrand.click({id})", ct).ConfigureAwait(false));

    public async Task TypeAsync(int id, string text, CancellationToken ct)
    {
        string encoded = JsonSerializer.Serialize(text);
        EnsureActionOk(await ExecuteScriptAsync($"window.__tdErrand.type({id}, {encoded})", ct).ConfigureAwait(false));
    }

    public async Task SelectAsync(int id, string value, CancellationToken ct)
    {
        string encoded = JsonSerializer.Serialize(value);
        EnsureActionOk(await ExecuteScriptAsync($"window.__tdErrand.select({id}, {encoded})", ct).ConfigureAwait(false));
    }

    public async Task ScrollAsync(int dy, CancellationToken ct) =>
        EnsureActionOk(await ExecuteScriptAsync($"window.__tdErrand.scroll({dy})", ct).ConfigureAwait(false));

    public void StopLoading()
    {
        if (_disposed || Dispatcher.HasShutdownStarted)
            return;

        Dispatcher.BeginInvoke(() =>
        {
            if (!_disposed && _webView.CoreWebView2 is { } core)
                core.Stop();
        });
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _navWaiter?.TrySetCanceled();

        if (Dispatcher.HasShutdownFinished)
            return;

        Dispatcher.BeginInvoke(() =>
        {
            try { _webView.Dispose(); } catch (Exception ex) when (ex is not OutOfMemoryException) { }
            try { Close(); } catch (Exception ex) when (ex is not OutOfMemoryException) { }
        }, WpfThreading.DispatcherPriority.Send);
    }

    private async Task<string> ExecuteScriptAsync(string expression, CancellationToken ct)
    {
        return await OnUiAsync(async () =>
        {
            ThrowIfDisposed();
            await _initTask;
            ct.ThrowIfCancellationRequested();
            return await _webView.CoreWebView2.ExecuteScriptAsync(expression);
        }).ConfigureAwait(false);
    }

    private Task OnUiAsync(Func<Task> action)
    {
        if (Dispatcher.CheckAccess())
            return action();
        return Dispatcher.InvokeAsync(action).Task.Unwrap();
    }

    private Task<T> OnUiAsync<T>(Func<Task<T>> action)
    {
        if (Dispatcher.CheckAccess())
            return action();
        return Dispatcher.InvokeAsync(action).Task.Unwrap();
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(WebViewErrandWindow));
    }

    private static void EnsureActionOk(string rawJson)
    {
        using var doc = JsonDocument.Parse(rawJson);
        var root = doc.RootElement;
        if (root.ValueKind == JsonValueKind.Object &&
            root.TryGetProperty("ok", out var ok) &&
            ok.ValueKind == JsonValueKind.False)
        {
            string message = GetString(root, "error") ?? T("Sayfa işlemi başarısız oldu.", "Page action failed.");
            throw new InvalidOperationException(message);
        }
    }

    private static string? GetString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;
}
