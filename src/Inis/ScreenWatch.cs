namespace Inis;

/// <summary>
/// Compares small grey copies of the screen. The baseline is taken right after the agent's own action, so the
/// agent's own change may be part of what is seen; the model looks again and waits longer when it was too early.
/// </summary>
public static class ScreenWatch
{
    public const int GridWidth = 160, GridHeight = 90;
    private const int CellDifference = 12, ChangedCells = 10;

    public static bool Differs(byte[] a, byte[] b)
    {
        int changed = 0;
        for (int i = 0; i < a.Length; i++)
            if (Math.Abs(a[i] - b[i]) > CellDifference && ++changed >= ChangedCells)
                return true;
        return false;
    }

    /// <summary>True when something changed and then stayed still for <paramref name="rest"/>.</summary>
    public static async Task<bool> WaitAsync(Func<byte[]> grab, TimeSpan limit, TimeSpan rest, CancellationToken ct, int intervalMs = 150)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var last = grab();
        bool changed = false;
        var stillSince = clock.Elapsed;
        while (clock.Elapsed < limit)
        {
            await Task.Delay(intervalMs, ct);
            var now = grab();
            if (Differs(last, now)) { changed = true; stillSince = clock.Elapsed; }
            else if (changed && clock.Elapsed - stillSince >= rest) return true;
            last = now;
        }
        return changed;
    }
}
