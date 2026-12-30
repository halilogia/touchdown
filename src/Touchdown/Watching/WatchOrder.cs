namespace Touchdown.Watching;

/// <summary>Reason a watch alert was raised.</summary>
public enum WatchAlertKind
{
    Matched,
    WindowClosed,
    BudgetReached,
    Error
}

/// <summary>Definition of a single watched window condition.</summary>
public sealed record WatchOrder(
    Guid Id,
    IntPtr WindowHandle,
    string WindowTitle,
    string ProcessName,
    string Condition,
    bool CloseOnMatch,
    double MaxCostUsd,
    DateTimeOffset StartedAt);

/// <summary>Alert emitted when a watch completes, stops, or encounters repeated errors.</summary>
public sealed record WatchAlert(
    WatchOrder Order,
    WatchAlertKind Kind,
    string Summary,
    double TotalCost);

/// <summary>Snapshot returned when capturing a watched window.</summary>
public sealed record WindowSnapshot(bool Exists, byte[] Grey, byte[] Jpeg);

/// <summary>Visible top-level window candidate for matching user queries.</summary>
public sealed record WindowCandidate(IntPtr Handle, string Title, string ProcessName);

/// <summary>Evaluates whether a changed window screenshot satisfies a watch condition.</summary>
public delegate Task<(bool Matched, string Summary, double Cost)> WatchJudgeFunc(
    WatchOrder order,
    byte[] jpeg,
    CancellationToken ct);
