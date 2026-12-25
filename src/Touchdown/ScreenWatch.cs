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

    /// <summary>For the small area around a click: a blinking cursor is not a change, something else standing there is.</summary>
    public const int ReplacedCells = GridWidth * GridHeight * 15 / 100;

    public static bool Differs(byte[] a, byte[] b, int cells = ChangedCells)
    {
        int changed = 0;
        for (int i = 0; i < a.Length; i++)
            if (Math.Abs(a[i] - b[i]) > CellDifference && ++changed >= cells)
                return true;
        return false;
    }

    /// <summary>How long an answer to the agent's own step is waited for before the model looks again.</summary>
    public static readonly TimeSpan ReplyTime = TimeSpan.FromSeconds(5);

    /// <summary>A step that changed nothing after this long had no effect, so there is no answer to wait for.</summary>
    public static readonly TimeSpan OwnChangeTime = TimeSpan.FromSeconds(4);

    /// <summary>Waits for the agent's own change and then for the answer to it, such as an opponent's move.</summary>
    public static async Task<bool> WaitForReplyAsync(Func<byte[]> grab, TimeSpan limit, TimeSpan rest, CancellationToken ct, byte[]? seen, int intervalMs = 150)
    {
        if (!await WaitAsync(grab, limit < OwnChangeTime ? limit : OwnChangeTime, rest, ct, intervalMs, seen)) return false;
        // Both changes may already have come together, so this second wait is short and its result does not matter.
        await WaitAsync(grab, limit < ReplyTime ? limit : ReplyTime, rest, ct, intervalMs);
        return true;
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
