using System.Drawing;

namespace Touchdown;

/// <summary>One physical display connected to this PC.</summary>
public sealed record DisplayMonitor(int Index, string DeviceName, Rectangle Bounds, Rectangle WorkArea, bool Primary);

/// <summary>Lists connected displays and chooses which one Touchdown works on.</summary>
public static class Monitors
{
    public static IReadOnlyList<DisplayMonitor> All()
    {
        var ordered = System.Windows.Forms.Screen.AllScreens
            .OrderByDescending(s => s.Primary)
            .ThenBy(s => s.Bounds.Left)
            .ThenBy(s => s.Bounds.Top)
            .ToList();
        var list = new List<DisplayMonitor>(ordered.Count);
        for (int i = 0; i < ordered.Count; i++)
            list.Add(new DisplayMonitor(i + 1, ordered[i].DeviceName, ordered[i].Bounds, ordered[i].WorkingArea, ordered[i].Primary));
        return list;
    }

    public static DisplayMonitor Resolve(
        IReadOnlyList<DisplayMonitor> all, string? setting, int? overrideIndex, Point? activeWindowCenter, Point? cursor)
    {
        if (all.Count == 0)
            throw new InvalidOperationException("No displays found.");
        if (overrideIndex is int idx && idx >= 1 && idx <= all.Count)
            return all[idx - 1];
        if (string.Equals(setting, AppSettings.PrimaryMonitor, StringComparison.OrdinalIgnoreCase))
            return PrimaryOf(all);
        if (!string.IsNullOrWhiteSpace(setting) && !string.Equals(setting, AppSettings.ActiveMonitor, StringComparison.OrdinalIgnoreCase))
            return all.FirstOrDefault(m => m.DeviceName.Equals(setting, StringComparison.OrdinalIgnoreCase)) ?? PrimaryOf(all);

        if (activeWindowCenter is { } win && all.FirstOrDefault(m => m.Bounds.Contains(win)) is { } winMonitor)
            return winMonitor;
        if (cursor is { } cur && all.FirstOrDefault(m => m.Bounds.Contains(cur)) is { } cursorMonitor)
            return cursorMonitor;
        return PrimaryOf(all);
    }

    public static string Describe(IReadOnlyList<DisplayMonitor> all, DisplayMonitor current)
    {
        if (all.Count <= 1) return "";
        return string.Join(", ", all.Select(m =>
            $"{m.Index}: {m.Bounds.Width}x{m.Bounds.Height}" +
            (m.Primary ? " primary" : "") +
            (m.Index == current.Index ? " (showing)" : "")));
    }

    private static DisplayMonitor PrimaryOf(IReadOnlyList<DisplayMonitor> all) =>
        all.FirstOrDefault(m => m.Primary) ?? all[0];
}
