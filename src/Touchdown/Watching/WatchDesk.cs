namespace Touchdown.Watching;

/// <summary>
/// Monitors up to <see cref="MaxActive"/> windows for visual changes and invokes a judge function
/// only when a window's grayscale grid differs from its baseline. Unchanged frames cost $0.
/// </summary>
public sealed class WatchDesk : IDisposable
{
    public const int MaxActive = 5;
    private const int MaxConsecutiveErrors = 3;
    private static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(4);

    private sealed class WatchEntry(WatchOrder order)
    {
        public WatchOrder Order { get; } = order;
        public byte[]? BaselineGrey { get; set; }
        public double TotalCost { get; set; }
        public int ConsecutiveErrors { get; set; }
    }

    private readonly Func<IntPtr, WindowSnapshot?> _capture;
    private readonly WatchJudgeFunc _judge;
    private readonly Func<bool>? _isBusy;
    private readonly Action<IntPtr>? _closeWindow;
    private readonly TimeSpan _interval;
    private readonly object _lock = new();
    private readonly List<WatchEntry> _entries = [];
    private readonly SemaphoreSlim _pollGate = new(1, 1);

    private CancellationTokenSource? _loopCts;
    private bool _disposed;

    public WatchDesk(
        Func<IntPtr, WindowSnapshot?> capture,
        WatchJudgeFunc judge,
        Func<bool>? isBusy = null,
        Action<IntPtr>? closeWindow = null,
        TimeSpan? interval = null)
    {
        ArgumentNullException.ThrowIfNull(capture);
        ArgumentNullException.ThrowIfNull(judge);

        var chosen = interval ?? DefaultInterval;
        if (chosen <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(interval), "Interval must be positive.");

        _capture = capture;
        _judge = judge;
        _isBusy = isBusy;
        _closeWindow = closeWindow;
        _interval = chosen;
    }

    public event Action? Changed;
    public event Action<WatchAlert>? Alerted;

    public IReadOnlyList<WatchOrder> Active
    {
        get
        {
            lock (_lock) return [.. _entries.Select(static e => e.Order)];
        }
    }

    public string? StatusLine
    {
        get
        {
            lock (_lock)
            {
                return _entries.Count switch
                {
                    0 => null,
                    1 => string.IsNullOrWhiteSpace(_entries[0].Order.WindowTitle)
                        ? T($"İzleniyor: {_entries[0].Order.Condition}", $"Watching: {_entries[0].Order.Condition}")
                        : T(
                            $"İzleniyor: {_entries[0].Order.WindowTitle} — {_entries[0].Order.Condition}",
                            $"Watching: {_entries[0].Order.WindowTitle} — {_entries[0].Order.Condition}"),
                    _ => T($"{_entries.Count} pencere izleniyor", $"Watching {_entries.Count} windows")
                };
            }
        }
    }

    public bool TryStart(WatchOrder order, out string error)
    {
        ArgumentNullException.ThrowIfNull(order);

        if (order.WindowHandle == IntPtr.Zero)
        {
            error = T("Geçerli bir pencere seçilmedi.", "No valid window handle was provided.");
            return false;
        }
        if (string.IsNullOrWhiteSpace(order.Condition))
        {
            error = T("İzleme koşulu boş olamaz.", "Watch condition cannot be empty.");
            return false;
        }

        CancellationTokenSource? loopToStart = null;
        lock (_lock)
        {
            if (_disposed)
            {
                error = T("İzleyici kapatıldı.", "Watch desk has been disposed.");
                return false;
            }
            if (_entries.Any(e => e.Order.Id == order.Id))
            {
                error = T("Bu izleme zaten etkin.", "A watch with the same id is already active.");
                return false;
            }
            if (_entries.Count >= MaxActive)
            {
                error = T(
                    $"En fazla {MaxActive} pencere aynı anda izlenebilir.",
                    $"At most {MaxActive} windows can be watched at once.");
                return false;
            }

            _entries.Add(new WatchEntry(order));
            if (_loopCts is null)
            {
                _loopCts = new CancellationTokenSource();
                loopToStart = _loopCts;
            }
        }

        error = string.Empty;
        Changed?.Invoke();

        if (loopToStart is not null)
            _ = RunLoopAsync(loopToStart);

        return true;
    }

    public void Start(WatchOrder order)
    {
        if (!TryStart(order, out var error))
            throw new InvalidOperationException(error);
    }

    public bool Cancel(Guid id)
    {
        CancellationTokenSource? loopToStop = null;
        bool removed;
        lock (_lock)
        {
            removed = _entries.RemoveAll(e => e.Order.Id == id) > 0;
            if (removed && _entries.Count == 0)
                loopToStop = DetachLoopLocked();
        }

        StopLoop(loopToStop);
        if (removed) Changed?.Invoke();
        return removed;
    }

    public void CancelAll()
    {
        CancellationTokenSource? loopToStop;
        bool any;
        lock (_lock)
        {
            any = _entries.Count > 0;
            _entries.Clear();
            loopToStop = DetachLoopLocked();
        }

        StopLoop(loopToStop);
        if (any) Changed?.Invoke();
    }

    public async Task PollOnceAsync(CancellationToken ct = default)
    {
        if (IsDisposed) return;

        await _pollGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (IsDisposed || _isBusy?.Invoke() == true) return;

            WatchEntry[] snapshot;
            lock (_lock) snapshot = [.. _entries];

            foreach (var entry in snapshot)
            {
                ct.ThrowIfCancellationRequested();
                if (!IsActive(entry) || IsDisposed) continue;
                if (_isBusy?.Invoke() == true) return;

                await PollEntryAsync(entry, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _pollGate.Release();
        }
    }

    public void Dispose()
    {
        CancellationTokenSource? loopToStop;
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _entries.Clear();
            loopToStop = DetachLoopLocked();
        }

        StopLoop(loopToStop);
        _pollGate.Dispose();
    }

    private bool IsDisposed
    {
        get { lock (_lock) return _disposed; }
    }

    private bool IsActive(WatchEntry entry)
    {
        lock (_lock) return _entries.Contains(entry);
    }

    private CancellationTokenSource? DetachLoopLocked()
    {
        var cts = _loopCts;
        _loopCts = null;
        return cts;
    }

    private static void StopLoop(CancellationTokenSource? cts)
    {
        if (cts is null) return;
        try { cts.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private async Task RunLoopAsync(CancellationTokenSource cts)
    {
        try
        {
            using var timer = new PeriodicTimer(_interval);
            while (await timer.WaitForNextTickAsync(cts.Token).ConfigureAwait(false))
            {
                if (IsDisposed || _entriesCount == 0) break;
                if (!_pollGate.Wait(0)) continue;
                try
                {
                    if (IsDisposed || _isBusy?.Invoke() == true) continue;
                    WatchEntry[] snapshot;
                    lock (_lock) snapshot = [.. _entries];
                    foreach (var entry in snapshot)
                    {
                        if (cts.IsCancellationRequested || !IsActive(entry)) continue;
                        if (_isBusy?.Invoke() == true) break;
                        await PollEntryAsync(entry, cts.Token).ConfigureAwait(false);
                    }
                }
                finally
                {
                    _pollGate.Release();
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown when all watches finish or Cancel/Dispose is called.
        }
        finally
        {
            lock (_lock)
            {
                if (ReferenceEquals(_loopCts, cts))
                    _loopCts = null;
            }
            cts.Dispose();
        }
    }

    private int _entriesCount
    {
        get { lock (_lock) return _entries.Count; }
    }

    private async Task PollEntryAsync(WatchEntry entry, CancellationToken ct)
    {
        WindowSnapshot? frame = _capture(entry.Order.WindowHandle);
        if (frame is null) return;

        if (!frame.Exists)
        {
            Complete(
                entry,
                WatchAlertKind.WindowClosed,
                T($"Pencere kapandı: {entry.Order.WindowTitle}", $"Window closed: {entry.Order.WindowTitle}"),
                closeOnMatch: false);
            return;
        }

        if (entry.BaselineGrey is null)
        {
            entry.BaselineGrey = (byte[])frame.Grey.Clone();
            return;
        }

        bool changed = entry.BaselineGrey.Length != frame.Grey.Length
            || ScreenWatch.Differs(entry.BaselineGrey, frame.Grey);
        if (!changed) return;

        entry.BaselineGrey = (byte[])frame.Grey.Clone();

        bool matched;
        string summary;
        double cost;
        try
        {
            (matched, summary, cost) = await _judge(entry.Order, frame.Jpeg, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (!IsActive(entry)) return;
            entry.ConsecutiveErrors++;
            if (entry.ConsecutiveErrors >= MaxConsecutiveErrors)
            {
                Complete(
                    entry,
                    WatchAlertKind.Error,
                    T(
                        $"İzleme hatası ({ex.GetType().Name}): {ex.Message}",
                        $"Watch error ({ex.GetType().Name}): {ex.Message}"),
                    closeOnMatch: false);
            }
            return;
        }

        if (!IsActive(entry)) return;

        entry.ConsecutiveErrors = 0;
        if (!double.IsNaN(cost) && !double.IsInfinity(cost) && cost > 0)
            entry.TotalCost += cost;

        if (matched)
        {
            Complete(entry, WatchAlertKind.Matched, summary, entry.Order.CloseOnMatch);
            return;
        }

        if (entry.Order.MaxCostUsd > 0 && entry.TotalCost >= entry.Order.MaxCostUsd)
        {
            Complete(
                entry,
                WatchAlertKind.BudgetReached,
                T(
                    $"Bütçe sınırına ulaşıldı ({entry.TotalCost:F4} USD).",
                    $"Budget limit reached ({entry.TotalCost:F4} USD)."),
                closeOnMatch: false);
        }
    }

    private void Complete(WatchEntry entry, WatchAlertKind kind, string summary, bool closeOnMatch)
    {
        CancellationTokenSource? loopToStop = null;
        double totalCost;
        lock (_lock)
        {
            if (!_entries.Remove(entry)) return;
            totalCost = entry.TotalCost;
            if (_entries.Count == 0)
                loopToStop = DetachLoopLocked();
        }

        StopLoop(loopToStop);
        Changed?.Invoke();

        if (closeOnMatch)
            _closeWindow?.Invoke(entry.Order.WindowHandle);

        Alerted?.Invoke(new WatchAlert(entry.Order, kind, summary, totalCost));
    }
}
