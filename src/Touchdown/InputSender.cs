using System.Runtime.InteropServices;

namespace Touchdown;

/// <summary>Sends real mouse and keyboard input. Whatever is pressed is always released.</summary>
internal static class InputSender
{
    private const uint LeftDown = 2, LeftUp = 4, RightDown = 8, RightUp = 16, Wheel = 0x800, KeyUp = 2, Unicode = 4, Extended = 1;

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

    public static async Task ClickAsync(int x, int y, bool right, int times, CancellationToken ct)
    {
        Native.SetCursorPos(x, y);
        await Task.Delay(40, ct);
        for (int i = 0; i < times; i++)
        {
            Mouse(right ? RightDown : LeftDown);
            try { await Task.Delay(35, CancellationToken.None); }
            finally { Mouse(right ? RightUp : LeftUp); }
            if (i + 1 < times) await Task.Delay(60, ct);
        }
    }

    public static void Move(int x, int y) => Native.SetCursorPos(x, y);

    public static async Task DragAsync(int x, int y, int x2, int y2, CancellationToken ct)
    {
        Native.SetCursorPos(x, y);
        await Task.Delay(60, ct);
        Mouse(LeftDown);
        try
        {
            for (int i = 1; i <= 12; i++)
            {
                await Task.Delay(15, ct);
                Native.SetCursorPos(x + (x2 - x) * i / 12, y + (y2 - y) * i / 12);
            }
            await Task.Delay(60, ct);
        }
        finally { Mouse(LeftUp); }
    }

    public static async Task ScrollAsync(int x, int y, int notches, CancellationToken ct)
    {
        Native.SetCursorPos(x, y);
        for (int i = 0; i < Math.Min(Math.Abs(notches), 30); i++)
        {
            Mouse(Wheel, notches > 0 ? unchecked((uint)-120) : 120);
            await Task.Delay(20, ct);
        }
    }

    public static void Press(ushort[] keys)
    {
        foreach (var key in keys) Key(key, '\0', 0);
        foreach (var key in keys.Reverse()) Key(key, '\0', KeyUp);
    }

    /// <summary>Presses letters one by one as real keys at a pace, for instruments and games that ignore text typed at once. A space is a rest.</summary>
    public static async Task PlayAsync(string text, int intervalMs, CancellationToken ct)
    {
        foreach (var c in text)
        {
            var pressed = KeysFor(c, Native.VkKeyScan(c));
            if (pressed.Length == 0) { await Task.Delay(intervalMs, ct); continue; }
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

    public static async Task TypeAsync(string text, CancellationToken ct)
    {
        foreach (var c in text.Replace("\r\n", "\n"))
        {
            if (c == '\n') Press([0x0D]);
            else { Key(0, c, Unicode); Key(0, c, Unicode | KeyUp); }
            await Task.Delay(4, ct);
        }
    }

    private static void Mouse(uint flags, uint data = 0) =>
        Send(new Native.Input { type = 0, u = new() { mouse = new() { dwFlags = flags, mouseData = data } } });

    private static void Key(ushort code, char letter, uint flags)
    {
        if (code is >= 0x21 and <= 0x2E or 0x5B) flags |= Extended;
        Send(new Native.Input { type = 1, u = new() { key = new() { wVk = code, wScan = letter, dwFlags = flags } } });
    }

    private static void Send(Native.Input input) => Native.SendInput(1, [input], Marshal.SizeOf<Native.Input>());
}
