namespace Touchdown;

/// <summary>Reads names of buttons, fields and password boxes through native COM UI Automation, with a time limit because some windows answer slowly.</summary>
internal static class ElementReader
{
    private static readonly object RunLock = new();
    private static Task? _running;

    /// <summary>Why the last reading failed, for the self-check and the log.</summary>
    public static string LastError { get; private set; } = "";

    public static async Task<IReadOnlyList<ScreenElement>> ReadAsync(IntPtr window, int width, int height, double scale, CancellationToken ct, int screenX = 0, int screenY = 0, int timeoutMs = 900) =>
        window == IntPtr.Zero ? [] : await Limited(() => NativeUiaReader.Read(window, width, height, scale, screenX, screenY), timeoutMs, ct) ?? [];

    public static async Task<IReadOnlyList<System.Drawing.Rectangle>> PasswordRectsAsync(IntPtr window, CancellationToken ct, int timeoutMs = 250) =>
        window == IntPtr.Zero ? [] : await Limited(() => NativeUiaReader.PasswordRects(window), timeoutMs, ct) ?? [];

    public static Task<string?> NameAtAsync(int x, int y, CancellationToken ct) =>
        Limited(() => NativeUiaReader.NameAt(x, y), 500, ct);

    public static Task<(string Name, bool Password)?> FocusedAsync(CancellationToken ct) =>
        LimitedValue(NativeUiaReader.Focused, 500, ct);

    public static Task<string?> FocusedValueAsync(CancellationToken ct) =>
        Limited(() => NativeUiaReader.FocusedValue()!, 150, ct);

    internal static (int X, int Y) ToViewPoint(double boxX, double boxY, double boxW, double boxH, int screenX, int screenY, double scale) =>
        ((int)((boxX + boxW / 2 - screenX) * scale), (int)((boxY + boxH / 2 - screenY) * scale));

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
