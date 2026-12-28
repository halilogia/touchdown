using System.Runtime.InteropServices;
using System.Text;

namespace Touchdown;

/// <summary>
/// Pastes text through the Windows clipboard so modern WinUI 3 editors (such as Windows 11 Notepad) do not drop or repeat
/// synthetic Unicode keystrokes. Keeps the user's previous clipboard intact and excludes temporary pastes from Clipboard History.
/// </summary>
internal static class ClipboardPaste
{
    private const uint CfText = 1, CfDib = 8, CfUnicodeText = 13, CfHDrop = 15, GmemMoveable = 0x0002;
    private const long MaxBackupBytes = 32 * 1024 * 1024;
    private static readonly string[] StartSearchProcesses = ["StartMenuExperienceHost", "SearchHost", "ShellExperienceHost"];

    private static readonly uint FormatExcludeMonitor = RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
    private static readonly uint FormatNoHistory = RegisterClipboardFormat("CanIncludeInClipboardHistory");
    private static readonly uint FormatNoCloud = RegisterClipboardFormat("CanUploadToCloudClipboard");
    private static readonly uint FormatHtml = RegisterClipboardFormat("HTML Format");
    private static readonly uint FormatRtf = RegisterClipboardFormat("Rich Text Format");

    [DllImport("user32.dll", SetLastError = true)] private static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool CloseClipboard();
    [DllImport("user32.dll", SetLastError = true)] private static extern bool EmptyClipboard();
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr GetClipboardData(uint format);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetClipboardData(uint format, IntPtr memory);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint EnumClipboardFormats(uint format);
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormat(string name);
    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();

    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr GlobalLock(IntPtr memory);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GlobalUnlock(IntPtr memory);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern UIntPtr GlobalSize(IntPtr memory);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr GlobalFree(IntPtr memory);

    /// <summary>True when clipboard paste is better than key-by-key typing for this text and target program.</summary>
    public static bool ShouldPaste(string text, string processName)
    {
        if (string.IsNullOrEmpty(text)) return false;
        if (text.Length == 1 && text[0] is >= ' ' and <= '~') return false;
        if (StartSearchProcesses.Any(p => p.Equals(processName, StringComparison.OrdinalIgnoreCase)) &&
            !text.Contains('\n') && !text.Contains('\r') && text.Length <= 40)
            return false;
        return true;
    }

    internal static string NormalizeForClipboard(string text) =>
        text.Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", "\r\n");

    /// <summary>
    /// Temporarily puts <paramref name="text"/> on the clipboard, runs <paramref name="sendPaste"/>, waits for the target app
    /// to read it, and restores the previous clipboard if nothing else changed it meanwhile. Returns false if the clipboard could not be opened.
    /// </summary>
    public static async Task<bool> TryPasteAsync(string text, Func<Task> sendPaste, Pace pace, CancellationToken ct)
    {
        if (!TryOpenClipboard()) return false;
        List<(uint Format, byte[] Data)> saved;
        try
        {
            saved = SnapshotLocked();
            EmptyClipboard();
            WritePrivacyFlags();
            var bytes = Encoding.Unicode.GetBytes(NormalizeForClipboard(text) + "\0");
            if (!WriteBytes(CfUnicodeText, bytes))
            {
                RestoreLocked(saved);
                return false;
            }
        }
        finally { CloseClipboard(); }

        uint seq = GetClipboardSequenceNumber();
        try
        {
            await sendPaste();
            await Task.Delay(Math.Max(150, pace.Of(150)), ct);
        }
        finally
        {
            if (GetClipboardSequenceNumber() == seq && TryOpenClipboard())
            {
                try { RestoreLocked(saved); }
                finally { CloseClipboard(); }
            }
        }
        return true;
    }

    internal static string? ReadUnicodeText()
    {
        if (!TryOpenClipboard()) return null;
        try
        {
            var handle = GetClipboardData(CfUnicodeText);
            if (handle == IntPtr.Zero) return null;
            var size = (long)GlobalSize(handle);
            if (size <= 0 || size > MaxBackupBytes) return null;
            var ptr = GlobalLock(handle);
            if (ptr == IntPtr.Zero) return null;
            try
            {
                var bytes = new byte[size];
                Marshal.Copy(ptr, bytes, 0, bytes.Length);
                var text = Encoding.Unicode.GetString(bytes);
                int end = text.IndexOf('\0');
                return end >= 0 ? text[..end] : text;
            }
            finally { GlobalUnlock(handle); }
        }
        finally { CloseClipboard(); }
    }

    private static uint[] SafeBackupFormats() =>
        new[] { CfUnicodeText, CfText, CfHDrop, CfDib, FormatHtml, FormatRtf }.Where(f => f != 0).ToArray();

    private static List<(uint Format, byte[] Data)> SnapshotLocked()
    {
        var saved = new List<(uint Format, byte[] Data)>();
        foreach (var format in SafeBackupFormats())
        {
            var handle = GetClipboardData(format);
            if (handle == IntPtr.Zero) continue;
            var size = (long)GlobalSize(handle);
            if (size <= 0 || size > MaxBackupBytes) continue;
            var ptr = GlobalLock(handle);
            if (ptr == IntPtr.Zero) continue;
            try
            {
                var bytes = new byte[size];
                Marshal.Copy(ptr, bytes, 0, bytes.Length);
                saved.Add((format, bytes));
            }
            finally { GlobalUnlock(handle); }
        }
        return saved;
    }

    private static void RestoreLocked(List<(uint Format, byte[] Data)> saved)
    {
        EmptyClipboard();
        if (saved.Count == 0) return;
        WritePrivacyFlags();
        foreach (var (format, data) in saved)
            WriteBytes(format, data);
    }

    private static void WritePrivacyFlags()
    {
        byte[] zero = [0, 0, 0, 0];
        if (FormatExcludeMonitor != 0) WriteBytes(FormatExcludeMonitor, zero);
        if (FormatNoHistory != 0) WriteBytes(FormatNoHistory, zero);
        if (FormatNoCloud != 0) WriteBytes(FormatNoCloud, zero);
    }

    private static bool WriteBytes(uint format, byte[] bytes)
    {
        var memory = GlobalAlloc(GmemMoveable, (UIntPtr)bytes.Length);
        if (memory == IntPtr.Zero) return false;
        var ptr = GlobalLock(memory);
        if (ptr == IntPtr.Zero) { GlobalFree(memory); return false; }
        try { Marshal.Copy(bytes, 0, ptr, bytes.Length); }
        finally { GlobalUnlock(memory); }
        if (SetClipboardData(format, memory) != IntPtr.Zero) return true;
        GlobalFree(memory);
        return false;
    }

    private static bool TryOpenClipboard(int attempts = 15, int delayMs = 15)
    {
        for (int i = 0; i < attempts; i++)
        {
            if (OpenClipboard(IntPtr.Zero)) return true;
            Thread.Sleep(delayMs);
        }
        return false;
    }
}
