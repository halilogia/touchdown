using System.Runtime.InteropServices;

namespace Touchdown;

/// <summary>Sends real mouse and keyboard input. Whatever is pressed is always released.</summary>
internal static class InputSender
{
    private const uint MoveFlag = 0x0001, LeftDown = 2, LeftUp = 4, RightDown = 8, RightUp = 16, MiddleDown = 32, MiddleUp = 64, Wheel = 0x800, VirtualDesk = 0x4000, Absolute = 0x8000, KeyUp = 2, Unicode = 4, Extended = 1;
    private const int SmCxScreen = 0, SmCyScreen = 1, SmXVirtualScreen = 76, SmYVirtualScreen = 77, SmCxVirtualScreen = 78, SmCyVirtualScreen = 79;

    private static readonly Dictionary<string, ushort> Keys = new()
    {
        ["ctrl"] = 0x11, ["control"] = 0x11, ["shift"] = 0x10, ["alt"] = 0x12, ["win"] = 0x5B, ["windows"] = 0x5B, ["meta"] = 0x5B,
        ["enter"] = 0x0D, ["return"] = 0x0D, ["esc"] = 0x1B, ["escape"] = 0x1B, ["tab"] = 0x09, ["space"] = 0x20, ["backspace"] = 0x08,
        ["delete"] = 0x2E, ["del"] = 0x2E, ["insert"] = 0x2D, ["home"] = 0x24, ["end"] = 0x23, ["pageup"] = 0x21, ["pagedown"] = 0x22,
        ["left"] = 0x25, ["up"] = 0x26, ["right"] = 0x27, ["down"] = 0x28, ["plus"] = 0xBB, ["minus"] = 0xBD, ["-"] = 0xBD,
        ["comma"] = 0xBC, [","] = 0xBC, ["period"] = 0xBE, ["."] = 0xBE
    };

    public static ushort[]? ParseKeys(string text)
    {
        var codes = new List<ushort>();
        foreach (var part in text.ToLowerInvariant().Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (Keys.TryGetValue(part, out var code)) codes.Add(code);
            else if (part.Length == 1 && (part[0] is (>= 'a' and <= 'z') or (>= '0' and <= '9'))) codes.Add(char.ToUpperInvariant(part[0]));
            else if (part[0] == 'f' && int.TryParse(part[1..], out var f) && f is >= 1 and <= 12) codes.Add((ushort)(0x6F + f));
            else return null;
        }
        return codes.Count is > 0 and <= 4 ? [.. codes] : null;
    }

    private const int ShortPress = 35, Glides = 10; // milliseconds between two positions of a gliding pointer
    private static int _agentX, _agentY;
    private static bool _hasAgentPos;

    internal static bool ShouldRestoreCursor(int holdMs) => holdMs <= 200;

    private static async Task VisualGlideAsync(int x, int y, Pace pace, Action<int, int>? moveVisual, CancellationToken ct)
    {
        if (pace.GlideMs > 0 && _hasAgentPos && moveVisual is not null)
        {
            int fromX = _agentX, fromY = _agentY;
            int steps = pace.GlideMs / Glides;
            for (int i = 1; i < steps; i++)
            {
                double part = (1 - Math.Cos(Math.PI * i / steps)) / 2; // slow at both ends
                moveVisual(fromX + (int)((x - fromX) * part), fromY + (int)((y - fromY) * part));
                await Task.Delay(Glides, ct);
            }
        }
        moveVisual?.Invoke(x, y);
        (_agentX, _agentY, _hasAgentPos) = (x, y, true);
    }

    /// <param name="holdMs">How long the button stays down. 0 is a normal click.</param>
    public static async Task ClickAsync(int x, int y, string op, int holdMs, Pace pace, CancellationToken ct,
        Action<int, int>? moveVisual = null, Action<int, int>? onClick = null)
    {
        var (down, up) = op switch { "right_click" => (RightDown, RightUp), "middle_click" => (MiddleDown, MiddleUp), _ => (LeftDown, LeftUp) };
        int times = op == "double_click" ? 2 : 1;
        await VisualGlideAsync(x, y, pace, moveVisual, ct);
        onClick?.Invoke(x, y);
        await Task.Delay(pace.Of(40), ct);
        bool hasSaved = Native.GetCursorPos(out var saved);
        try
        {
            Native.SetCursorPos(x, y);
            for (int i = 0; i < times; i++)
            {
                Mouse(down);
                try { await Task.Delay(Math.Max(ShortPress, holdMs), holdMs > 0 ? ct : CancellationToken.None); }
                finally { Mouse(up); }
                if (i + 1 < times) await Task.Delay(60, ct);
            }
        }
        finally
        {
            if (hasSaved && ShouldRestoreCursor(holdMs)) Native.SetCursorPos(saved.X, saved.Y);
        }
    }

    public static void Move(int x, int y) => Native.SetCursorPos(x, y);

    /// <summary>Moves the real pointer and visual cursor for hover actions (such as reading a tooltip).</summary>
    public static async Task GlideAsync(int x, int y, Pace pace, CancellationToken ct, Action<int, int>? moveVisual = null)
    {
        if (pace.GlideMs > 0 && Native.GetCursorPos(out var from))
        {
            int steps = pace.GlideMs / Glides;
            for (int i = 1; i < steps; i++)
            {
                double part = (1 - Math.Cos(Math.PI * i / steps)) / 2; // slow at both ends
                int cx = from.X + (int)((x - from.X) * part), cy = from.Y + (int)((y - from.Y) * part);
                Native.SetCursorPos(cx, cy);
                moveVisual?.Invoke(cx, cy);
                await Task.Delay(Glides, ct);
            }
        }
        Native.SetCursorPos(x, y);
        moveVisual?.Invoke(x, y);
        (_agentX, _agentY, _hasAgentPos) = (x, y, true);
    }

    internal static (int Dx, int Dy) NormalizeAbsolute(int x, int y, int vLeft, int vTop, int vWidth, int vHeight) => (
        Math.Clamp((int)Math.Round((x - vLeft) * 65535.0 / Math.Max(1, vWidth - 1)), 0, 65535),
        Math.Clamp((int)Math.Round((y - vTop) * 65535.0 / Math.Max(1, vHeight - 1)), 0, 65535));

    private static void MoveAbsolute(int x, int y)
    {
        int vLeft = Native.GetSystemMetrics(SmXVirtualScreen);
        int vTop = Native.GetSystemMetrics(SmYVirtualScreen);
        int vWidth = Native.GetSystemMetrics(SmCxVirtualScreen);
        int vHeight = Native.GetSystemMetrics(SmCyVirtualScreen);
        if (vWidth <= 0 || vHeight <= 0)
        {
            vLeft = 0; vTop = 0;
            vWidth = Native.GetSystemMetrics(SmCxScreen);
            vHeight = Native.GetSystemMetrics(SmCyScreen);
        }
        var (dx, dy) = NormalizeAbsolute(x, y, vLeft, vTop, vWidth, vHeight);
        Send(new Native.Input { type = 0, u = new() { mouse = new() { dx = dx, dy = dy, dwFlags = MoveFlag | Absolute | VirtualDesk } } });
    }

    public static async Task DragAsync(int x, int y, int x2, int y2, Pace pace, CancellationToken ct,
        Action<int, int>? moveVisual = null, Action<int, int>? onClick = null)
    {
        await VisualGlideAsync(x, y, pace, moveVisual, ct);
        onClick?.Invoke(x, y);
        await Task.Delay(pace.Of(60), ct);
        bool hasSaved = Native.GetCursorPos(out var saved);
        try
        {
            MoveAbsolute(x, y);
            await Task.Delay(25, ct);
            Mouse(LeftDown);
            try
            {
                for (int i = 1; i <= 12; i++)
                {
                    await Task.Delay(pace.Of(15), ct);
                    int cx = x + (x2 - x) * i / 12, cy = y + (y2 - y) * i / 12;
                    MoveAbsolute(cx, cy);
                    moveVisual?.Invoke(cx, cy);
                }
                await Task.Delay(pace.Of(60), ct);
            }
            finally { Mouse(LeftUp); }
            (_agentX, _agentY, _hasAgentPos) = (x2, y2, true);
        }
        finally
        {
            if (hasSaved) Native.SetCursorPos(saved.X, saved.Y);
        }
    }

    /// <summary>
    /// Draws a sequence of continuous mouse strokes using pure absolute <c>SendInput</c> (no mixed <c>SetCursorPos</c>),
    /// which modern WinUI 3 apps such as Windows 11 Paint require to register smooth freehand ink.
    /// </summary>
    public static async Task SketchAsync(
        IReadOnlyList<IReadOnlyList<(int X, int Y)>> strokes, Pace pace, CancellationToken ct,
        Action<int, int>? moveVisual = null, Action<int, int>? onClick = null)
    {
        int stepMs = pace.LetterMs <= 1 ? 3 : pace.LetterMs >= 20 ? 10 : 5;
        bool hasSaved = Native.GetCursorPos(out var saved);
        try
        {
            foreach (var stroke in strokes)
            {
                if (stroke.Count == 0) continue;
                ct.ThrowIfCancellationRequested();
                var start = stroke[0];
                MoveAbsolute(start.X, start.Y);
                moveVisual?.Invoke(start.X, start.Y);
                onClick?.Invoke(start.X, start.Y);
                await Task.Delay(25, ct);
                Mouse(LeftDown);
                try
                {
                    await Task.Delay(15, CancellationToken.None);
                    for (int i = 1; i < stroke.Count; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        var p = stroke[i];
                        MoveAbsolute(p.X, p.Y);
                        moveVisual?.Invoke(p.X, p.Y);
                        await Task.Delay(stepMs, ct);
                    }
                    await Task.Delay(15, CancellationToken.None);
                }
                finally { Mouse(LeftUp); }
                (_agentX, _agentY, _hasAgentPos) = (stroke[^1].X, stroke[^1].Y, true);
                await Task.Delay(25, ct);
            }
        }
        finally
        {
            if (hasSaved) Native.SetCursorPos(saved.X, saved.Y);
        }
    }

    public static async Task ScrollAsync(int x, int y, int notches, CancellationToken ct, Action<int, int>? moveVisual = null)
    {
        moveVisual?.Invoke(x, y);
        (_agentX, _agentY, _hasAgentPos) = (x, y, true);
        bool hasSaved = Native.GetCursorPos(out var saved);
        try
        {
            Native.SetCursorPos(x, y);
            for (int i = 0; i < Math.Min(Math.Abs(notches), 30); i++)
            {
                Mouse(Wheel, notches > 0 ? unchecked((uint)-120) : 120);
                await Task.Delay(20, ct);
            }
        }
        finally
        {
            if (hasSaved) Native.SetCursorPos(saved.X, saved.Y);
        }
    }

    public static void Press(ushort[] keys)
    {
        var inputs = new Native.Input[keys.Length * 2];
        for (int i = 0; i < keys.Length; i++) inputs[i] = MakeKey(keys[i], '\0', 0);
        for (int i = 0; i < keys.Length; i++) inputs[keys.Length + i] = MakeKey(keys[keys.Length - 1 - i], '\0', KeyUp);
        Send(inputs);
    }

    /// <summary>Holds keys down while something else is done, and always lets them go.</summary>
    public static async Task HoldAsync(ushort[] keys, Func<Task> meanwhile)
    {
        foreach (var key in keys) Key(key, '\0', 0);
        try { await meanwhile(); }
        finally { foreach (var key in keys.Reverse()) Key(key, '\0', KeyUp); }
    }

    /// <summary>Presses letters one by one as real keys at a pace, for musical instruments and rhythm games. A space is a rest.</summary>
    public static async Task PlayAsync(string text, int intervalMs, CancellationToken ct)
    {
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c)) { await Task.Delay(intervalMs, ct); continue; }
            var pressed = KeysFor(c, Native.VkKeyScan(c));
            if (pressed.Length == 0)
            {
                Send(MakeKey(0, c, Unicode), MakeKey(0, c, Unicode | KeyUp));
                await Task.Delay(intervalMs, ct);
                continue;
            }
            foreach (var key in pressed) Key(key, '\0', 0);
            try { await Task.Delay(intervalMs * 2 / 3, ct); }
            finally { foreach (var key in pressed.Reverse()) Key(key, '\0', KeyUp); }
            await Task.Delay(intervalMs - intervalMs * 2 / 3, ct);
        }
    }

    /// <summary>The keys that write a letter on this keyboard. Nothing for a rest, for letters it does not have and for those that need Ctrl or Alt.</summary>
    internal static ushort[] KeysFor(char c, short scan)
    {
        if (char.IsWhiteSpace(c) || scan == -1 || (scan >> 8 & 6) != 0) return [];
        var code = (ushort)(scan & 0xFF);
        return (scan >> 8 & 1) != 0 ? [0x10, code] : [code];
    }

    public static async Task TypeAsync(string text, Pace pace, CancellationToken ct, string processName = "",
        Func<CancellationToken, Task<string?>>? readFocusedValue = null)
    {
        if (ClipboardPaste.ShouldPaste(text, processName))
        {
            string? before = readFocusedValue is not null ? await readFocusedValue(ct) : null;
            if (await ClipboardPaste.TryPasteAsync(text, () => PasteShortcutAsync(ct), pace, ct))
            {
                if (before is null || await readFocusedValue!(ct) != before) return;
            }
        }
        await TypeByKeysAsync(text, pace, ct);
    }

    private static Task PasteShortcutAsync(CancellationToken ct) =>
        HoldAsync([0x11], async () =>
        {
            await Task.Delay(15, ct);
            Send(MakeKey(0x56, '\0', 0), MakeKey(0x56, '\0', KeyUp));
            await Task.Delay(15, CancellationToken.None);
        });

    private const int MaxBatchChars = 16;

    internal static async Task TypeByKeysAsync(string text, Pace pace, CancellationToken ct)
    {
        var normalized = text.Replace("\r\n", "\n").Replace("\r", "\n");
        if (pace.LetterMs >= 20)
        {
            for (int i = 0; i < normalized.Length; i++)
            {
                bool isCommitKey = normalized[i] is ' ' or '\n';
                Send(BuildUnicodeInputs(normalized, ref i));
                await Task.Delay(isCommitKey ? Math.Max(pace.LetterMs, 150) : pace.LetterMs, ct);
            }
            return;
        }
        var (wordGap, spaceGap) = BatchGaps(pace);
        foreach (var (inputs, isSpace) in BuildWordBatches(normalized))
        {
            Send(inputs);
            await Task.Delay(isSpace ? spaceGap : WordGapFor(wordGap, inputs.Length), ct);
        }
    }

    internal static (int WordGapMs, int SpaceGapMs) BatchGaps(Pace pace) =>
        pace.LetterMs <= 1 ? (20, 130) : (25, 150);

    internal static int WordGapFor(int baseWordGapMs, int inputCount) =>
        Math.Max(baseWordGapMs, (inputCount / 2) * 3);

    /// <summary>Groups non-space characters into atomic word batches and keeps spaces/newlines separate so browser keyup handlers see every word cleanly.</summary>
    internal static List<(Native.Input[] Inputs, bool IsSpace)> BuildWordBatches(string text)
    {
        var normalized = text.Replace("\r\n", "\n").Replace("\r", "\n");
        var batches = new List<(Native.Input[] Inputs, bool IsSpace)>();
        var current = new List<Native.Input>();
        int chars = 0;
        void Flush()
        {
            if (current.Count == 0) return;
            batches.Add(([.. current], false));
            current.Clear();
            chars = 0;
        }

        for (int i = 0; i < normalized.Length; i++)
        {
            char c = normalized[i];
            if (c is ' ' or '\n')
            {
                Flush();
                batches.Add((BuildUnicodeInputs(normalized, ref i), true));
                continue;
            }
            current.AddRange(BuildUnicodeInputs(normalized, ref i));
            if (++chars >= MaxBatchChars) Flush();
        }
        Flush();
        return batches;
    }

    /// <summary>Builds an atomic down/up input pair for one character (real VK_SPACE/VK_RETURN for space/newline, or four inputs for a UTF-16 surrogate pair).</summary>
    internal static Native.Input[] BuildUnicodeInputs(string normalized, ref int index)
    {
        char c = normalized[index];
        if (c == '\n') return [MakeKey(0x0D, '\0', 0), MakeKey(0x0D, '\0', KeyUp)];
        if (c == '\t') return [MakeKey(0x09, '\0', 0), MakeKey(0x09, '\0', KeyUp)];
        if (c == ' ') return [MakeKey(0x20, '\0', 0), MakeKey(0x20, '\0', KeyUp)];
        if (char.IsHighSurrogate(c) && index + 1 < normalized.Length && char.IsLowSurrogate(normalized[index + 1]))
        {
            char low = normalized[++index];
            return [MakeKey(0, c, Unicode), MakeKey(0, low, Unicode), MakeKey(0, low, Unicode | KeyUp), MakeKey(0, c, Unicode | KeyUp)];
        }
        return [MakeKey(0, c, Unicode), MakeKey(0, c, Unicode | KeyUp)];
    }

    private static void Mouse(uint flags, uint data = 0) =>
        Send(new Native.Input { type = 0, u = new() { mouse = new() { dwFlags = flags, mouseData = data } } });

    private static void Key(ushort code, char letter, uint flags) => Send(MakeKey(code, letter, flags));

    private static Native.Input MakeKey(ushort code, char letter, uint flags)
    {
        if (code is >= 0x21 and <= 0x2E or 0x5B) flags |= Extended;
        return new Native.Input { type = 1, u = new() { key = new() { wVk = code, wScan = letter, dwFlags = flags } } };
    }

    private static void Send(params Native.Input[] inputs) => Native.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Native.Input>());
}
