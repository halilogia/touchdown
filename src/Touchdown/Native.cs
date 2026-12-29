using System.Runtime.InteropServices;

namespace Touchdown;

internal static class Native
{
    [StructLayout(LayoutKind.Sequential)]
    public struct MouseInput { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)]
    public struct KeyInput { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Explicit)]
    public struct InputUnion { [FieldOffset(0)] public MouseInput mouse; [FieldOffset(0)] public KeyInput key; }
    [StructLayout(LayoutKind.Sequential)]
    public struct Input { public uint type; public InputUnion u; }
    [StructLayout(LayoutKind.Sequential)]
    public struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    public struct KeyboardHook { public uint vkCode, scanCode, flags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)]
    public struct MouseHook { public Point pt; public uint mouseData, flags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)]
    public struct Message { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public Point pt; }

    public delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)] public static extern uint SendInput(uint count, Input[] inputs, int size);
    [StructLayout(LayoutKind.Sequential)] public struct LastInput { public uint size, time; }
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInput info);
    /// <summary>Milliseconds since the mouse or keyboard was last used.</summary>
    public static uint IdleTime()
    {
        var info = new LastInput { size = 8 };
        return GetLastInputInfo(ref info) ? unchecked((uint)Environment.TickCount - info.time) : 0;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "VkKeyScanW")] public static extern short VkKeyScan(char c);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    public static bool IsKeyDown(int key) => GetAsyncKeyState(key) < 0;
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr window, char[] text, int length);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int MessageBox(IntPtr owner, string text, string caption, uint type);
    [DllImport("user32.dll", SetLastError = true)] public static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint thread);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool PostThreadMessage(uint threadId, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] public static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] public static extern int GetMessage(out Message message, IntPtr window, uint min, uint max);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr GetModuleHandle(string? name);
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();

    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")] public static extern bool SetWindowDisplayAffinity(IntPtr window, uint affinity);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr window, int id);
    [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetLong(IntPtr window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetLong(IntPtr window, int index, IntPtr value);

    public const long ClickThrough = 0x20, NoActivate = 0x08000000, ToolWindow = 0x80;

    public static void SetExtendedStyle(IntPtr window, long style, bool on)
    {
        long now = GetLong(window, -20);
        SetLong(window, -20, (IntPtr)(on ? now | style : now & ~style));
    }

    /// <summary>Keeps a window out of every screenshot, so the model never sees or reads the program's own bar.</summary>
    public static bool HideFromScreenshots(IntPtr window) => SetWindowDisplayAffinity(window, 0x11);

    public static bool IsOwnWindow(IntPtr window)
    {
        GetWindowThreadProcessId(window, out var id);
        return id == Environment.ProcessId;
    }

    public static string WindowTitle(IntPtr window)
    {
        var buffer = new char[256];
        return new string(buffer, 0, GetWindowText(window, buffer, buffer.Length));
    }

    public static string ProcessName(IntPtr window)
    {
        if (window == IntPtr.Zero) return "";
        GetWindowThreadProcessId(window, out var id);
        if (id == 0) return "";
        try { using var p = System.Diagnostics.Process.GetProcessById((int)id); return p.ProcessName; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return ""; }
    }
}
