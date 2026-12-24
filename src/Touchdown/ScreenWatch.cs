namespace Touchdown;

/// <summary>
/// Compares small grey copies of the screen. A wait starts from the picture the model decided on, so a change that
/// came while the model was thinking or the program was clicking is not missed. The agent's own change counts too;
/// the model looks again and waits longer when it was too early.
/// </summary>
public static class ScreenWatch
{
    public const int GridWidth = 160, GridHeight = 90;
    public static readonly TimeSpan Restless = TimeSpan.FromSeconds(3);
    private const int CellDifference = 12, ChangedCells = 10;

    public static bool Differs(byte[] a, byte[] b)
    {
        int changed = 0;
        for (int i = 0; i < a.Length; i++)
            if (Math.Abs(a[i] - b[i]) > CellDifference && ++changed >= ChangedCells)
                return true;
        return false;
    }

    /// <summary>
    /// True when something changed and then stayed still for <paramref name="rest"/>. A screen that never rests (clock,
    /// video, advert) counts as changed after <see cref="Restless"/>.
    /// </summary>
    public static async Task<bool> WaitAsync(Func<byte[]> grab, TimeSpan limit, TimeSpan rest, CancellationToken ct, int intervalMs = 150, byte[]? seen = null)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var last = grab();
        bool changed = seen is not null && Differs(seen, last);
        TimeSpan stillSince = clock.Elapsed, firstChange = clock.Elapsed;
        while (clock.Elapsed < limit)
        {
            await Task.Delay(intervalMs, ct);
            var now = grab();
            if (Differs(last, now))
            {
                if (!changed) firstChange = clock.Elapsed;
                changed = true;
                stillSince = clock.Elapsed;
            }
            if (changed && (clock.Elapsed - stillSince >= rest || clock.Elapsed - firstChange >= Restless)) return true;
            last = now;
        }
        return changed;
    }
}
