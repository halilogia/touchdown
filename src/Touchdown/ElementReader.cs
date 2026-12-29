using System.Windows.Automation;

namespace Touchdown;

/// <summary>Reads names of buttons and fields through Windows UI Automation, with a time limit because some windows answer slowly.</summary>
internal static class ElementReader
{
    private const int Most = 120;
    private static readonly object RunLock = new();
    private static Task? _running;

    /// <summary>Why the last reading failed, for the self-check and the log.</summary>
    public static string LastError { get; private set; } = "";

    private static readonly ControlType[] Kinds =
    [
        ControlType.Button, ControlType.Edit, ControlType.Hyperlink, ControlType.CheckBox, ControlType.ComboBox, ControlType.ListItem,
        ControlType.MenuItem, ControlType.RadioButton, ControlType.TabItem, ControlType.TreeItem
    ];

    public static async Task<IReadOnlyList<ScreenElement>> ReadAsync(IntPtr window, int width, int height, double scale, CancellationToken ct, int screenX = 0, int screenY = 0, int timeoutMs = 900) =>
        window == IntPtr.Zero ? [] : await Limited(() => Read(window, width, height, scale, screenX, screenY), timeoutMs, ct) ?? [];

    public static Task<string?> NameAtAsync(int x, int y, CancellationToken ct) =>
        Limited<string>(() => AutomationElement.FromPoint(new System.Windows.Point(x, y))?.Current.Name ?? "", 500, ct);

    public static Task<(string Name, bool Password)?> FocusedAsync(CancellationToken ct) => LimitedValue(() =>
    {
        var e = AutomationElement.FocusedElement;
        return e is null ? ("", false) : (e.Current.Name ?? "", e.Current.IsPassword);
    }, 500, ct);

    public static Task<string?> FocusedValueAsync(CancellationToken ct) => Limited<string>(() =>
    {
        var e = AutomationElement.FocusedElement;
        return e is not null && e.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern)
            ? ((ValuePattern)pattern).Current.Value ?? ""
            : null!;
    }, 150, ct);

    internal static (int X, int Y) ToViewPoint(double boxX, double boxY, double boxW, double boxH, int screenX, int screenY, double scale) =>
        ((int)((boxX + boxW / 2 - screenX) * scale), (int)((boxY + boxH / 2 - screenY) * scale));

    private static List<ScreenElement> Read(IntPtr window, int width, int height, double scale, int screenX, int screenY)
    {
        var request = new CacheRequest();
        request.Add(AutomationElement.NameProperty);
        request.Add(AutomationElement.ControlTypeProperty);
        request.Add(AutomationElement.BoundingRectangleProperty);
        var kinds = new OrCondition([.. Kinds.Select(k => new PropertyCondition(AutomationElement.ControlTypeProperty, k))]);
        var visible = new AndCondition(kinds, new PropertyCondition(AutomationElement.IsOffscreenProperty, false));

        AutomationElementCollection found;
        using (request.Activate())
            found = AutomationElement.FromHandle(window).FindAll(TreeScope.Descendants, visible);

        var list = new List<ScreenElement>();
        foreach (AutomationElement e in found)
        {
            var box = e.Cached.BoundingRectangle;
            var name = (e.Cached.Name ?? "").Replace('\n', ' ').Trim();
            if (box.IsEmpty || box.Width < 4 || box.Height < 4 || name.Length == 0) continue;
            var (x, y) = ToViewPoint(box.X, box.Y, box.Width, box.Height, screenX, screenY, scale);
            if (x < 0 || y < 0 || x >= width || y >= height) continue;
            var kind = e.Cached.ControlType.ProgrammaticName.Replace("ControlType.", "");
            list.Add(new ScreenElement(list.Count + 1, kind, name.Length > 80 ? name[..80] : name, x, y));
            if (list.Count == Most) break;
        }
        return list;
    }

    private static async Task<T?> Limited<T>(Func<T> read, int ms, CancellationToken ct) where T : class
    {
        Task<T?> task;
        lock (RunLock)
        {
            // A window that did not answer last time may still be busy: do not pile up requests on it.
            if (_running is { IsCompleted: false }) return null;
            task = Task.Run(() => { try { return read(); } catch (Exception e) { LastError = $"{e.GetType().Name}: {e.Message}"; return null; } }, CancellationToken.None);
            _running = task;
        }
        using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var delay = Task.Delay(ms, delayCts.Token);
        if (await Task.WhenAny(task, delay) == task)
        {
            delayCts.Cancel();
            return await task;
        }
        ct.ThrowIfCancellationRequested();
        return null;
    }

    private static async Task<T?> LimitedValue<T>(Func<T> read, int ms, CancellationToken ct) where T : struct
    {
        var boxed = await Limited<object>(() => read(), ms, ct);
        return boxed is T value ? value : null;
    }
}
