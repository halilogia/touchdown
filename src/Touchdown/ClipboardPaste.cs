using System.Runtime.InteropServices;
using System.Text;

namespace Touchdown;

/// <summary>
/// Pastes text through the Windows clipboard so modern WinUI 3 editors (such as Windows 11 Notepad) do not drop or repeat
/// synthetic Unicode keystrokes. Preserves the user's previous clipboard intact, refuses to touch the clipboard when a
/// lossless backup cannot be taken, and excludes temporary pastes from Clipboard History.
/// </summary>
internal static class ClipboardPaste
{
    internal const uint CfText = 1, CfOemText = 7, CfDib = 8, CfUnicodeText = 13, CfHDrop = 15, CfLocale = 16, CfDibV5 = 17;
    internal const long MaxBackupBytes = 32 * 1024 * 1024;
    private const uint GmemMoveable = 0x0002;

    internal static readonly uint FormatExcludeMonitor = RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
    internal static readonly uint FormatNoHistory = RegisterClipboardFormat("CanIncludeInClipboardHistory");
    internal static readonly uint FormatNoCloud = RegisterClipboardFormat("CanUploadToCloudClipboard");
    internal static readonly uint FormatHtml = RegisterClipboardFormat("HTML Format");
    internal static readonly uint FormatRtf = RegisterClipboardFormat("Rich Text Format");

    internal interface IClipboardBackend
    {
        bool TryOpen();
        void Close();
        bool Empty();
        uint GetSequenceNumber();
        bool TryEnumFormats(out IReadOnlyList<uint> formats);
        bool TryReadBytes(uint format, long maxBytes, out byte[] data);
        bool TryWriteBytes(uint format, byte[] data);
    }

    private static readonly IClipboardBackend DefaultBackend = new Win32ClipboardBackend();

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

    /// <summary>True for Windows 11 Notepad (WinUI 3 RichEdit drops Unicode keystrokes) or multi-line text blocks.</summary>
    public static bool ShouldPaste(string text, string processName)
    {
        if (string.IsNullOrEmpty(text)) return false;
        return processName.Equals("Notepad", StringComparison.OrdinalIgnoreCase) || text.Contains('\n') || text.Contains('\r');
    }

    internal static string NormalizeForClipboard(string text) =>
        text.Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", "\r\n");

    /// <summary>Known HGLOBAL-backed formats that can be backed up and restored losslessly as raw bytes.</summary>
    internal static bool IsSupportedBackupFormat(uint format) =>
        format is CfUnicodeText or CfText or CfOemText or CfLocale or CfHDrop or CfDib or CfDibV5
        || (format != 0 && (format == FormatHtml || format == FormatRtf || format == FormatExcludeMonitor || format == FormatNoHistory || format == FormatNoCloud));

    /// <summary>
    /// Temporarily puts <paramref name="text"/> on the clipboard, runs <paramref name="sendPaste"/>, waits for the target app
    /// to read it, and restores the previous clipboard if nothing else changed it meanwhile. Returns false without modifying
    /// the clipboard when it cannot be opened or when a complete, safe backup cannot be taken.
    /// </summary>
    public static Task<bool> TryPasteAsync(string text, Func<Task> sendPaste, Pace pace, CancellationToken ct) =>
        TryPasteAsync(text, sendPaste, pace, ct, DefaultBackend);

    internal static async Task<bool> TryPasteAsync(string text, Func<Task> sendPaste, Pace pace, CancellationToken ct, IClipboardBackend backend)
    {
        if (!backend.TryOpen()) return false;
        List<(uint Format, byte[] Data)> saved;
        uint seq;
        try
        {
            if (!TrySnapshotLocked(backend, out saved)) return false;
            if (!backend.Empty()) return false;
            WritePrivacyFlags(backend);
            var bytes = Encoding.Unicode.GetBytes(NormalizeForClipboard(text) + "\0");
            if (!backend.TryWriteBytes(CfUnicodeText, bytes))
            {
                RestoreLocked(backend, saved);
                return false;
            }
            seq = backend.GetSequenceNumber();
        }
        finally { backend.Close(); }

        try
        {
            await sendPaste();
            await Task.Delay(Math.Max(150, pace.Of(150)), ct);
        }
        finally
        {
            if (backend.GetSequenceNumber() == seq && backend.TryOpen())
            {
                try
                {
                    // Re-check under the clipboard lock so a copy made between the pre-check and TryOpen is never overwritten.
                    if (backend.GetSequenceNumber() == seq)
                        RestoreLocked(backend, saved);
                }
                finally { backend.Close(); }
            }
        }
        return true;
    }

    internal static string? ReadUnicodeText() => ReadUnicodeText(DefaultBackend);

    internal static string? ReadUnicodeText(IClipboardBackend backend)
    {
        if (!backend.TryOpen()) return null;
        try
        {
            if (!backend.TryReadBytes(CfUnicodeText, MaxBackupBytes, out var bytes)) return null;
            var text = Encoding.Unicode.GetString(bytes);
            int end = text.IndexOf('\0');
            return end >= 0 ? text[..end] : text;
        }
        finally { backend.Close(); }
    }

    private static bool TrySnapshotLocked(IClipboardBackend backend, out List<(uint Format, byte[] Data)> saved)
    {
        saved = [];
        if (!backend.TryEnumFormats(out var formats)) return false;
        long totalBytes = 0;
        foreach (var format in formats)
        {
            if (!IsSupportedBackupFormat(format)) return false;
            long remaining = MaxBackupBytes - totalBytes;
            if (remaining <= 0 || !backend.TryReadBytes(format, remaining, out var data)) return false;
            totalBytes += data.Length;
            saved.Add((format, data));
        }
        return true;
    }

    private static void RestoreLocked(IClipboardBackend backend, List<(uint Format, byte[] Data)> saved)
    {
        if (!backend.Empty()) return;
        if (saved.Count == 0) return;
        var existing = new HashSet<uint>(saved.Select(s => s.Format));
        WritePrivacyFlags(backend, existing);
        foreach (var (format, data) in saved)
            backend.TryWriteBytes(format, data);
    }

    private static void WritePrivacyFlags(IClipboardBackend backend, HashSet<uint>? skip = null)
    {
        byte[] zero = [0, 0, 0, 0];
        if (FormatExcludeMonitor != 0 && skip?.Contains(FormatExcludeMonitor) != true) backend.TryWriteBytes(FormatExcludeMonitor, zero);
        if (FormatNoHistory != 0 && skip?.Contains(FormatNoHistory) != true) backend.TryWriteBytes(FormatNoHistory, zero);
        if (FormatNoCloud != 0 && skip?.Contains(FormatNoCloud) != true) backend.TryWriteBytes(FormatNoCloud, zero);
    }

    private sealed class Win32ClipboardBackend : IClipboardBackend
    {
        public bool TryOpen()
        {
            for (int i = 0; i < 15; i++)
            {
                if (OpenClipboard(IntPtr.Zero)) return true;
                Thread.Sleep(15);
            }
            return false;
        }

        public void Close() => CloseClipboard();
        public bool Empty() => EmptyClipboard();
        public uint GetSequenceNumber() => GetClipboardSequenceNumber();

        public bool TryEnumFormats(out IReadOnlyList<uint> formats)
        {
            var list = new List<uint>();
            uint format = 0;
            while (true)
            {
                Marshal.SetLastPInvokeError(0);
                format = EnumClipboardFormats(format);
                if (format == 0)
                {
                    if (Marshal.GetLastWin32Error() != 0)
                    {
                        formats = [];
                        return false;
                    }
                    break;
                }
                list.Add(format);
            }
            formats = list;
            return true;
        }

        public bool TryReadBytes(uint format, long maxBytes, out byte[] data)
        {
            data = [];
            var handle = GetClipboardData(format);
            if (handle == IntPtr.Zero) return false;
            var size = (long)GlobalSize(handle);
            if (size <= 0 || size > maxBytes) return false;
            var ptr = GlobalLock(handle);
            if (ptr == IntPtr.Zero) return false;
            try
            {
                data = new byte[size];
                Marshal.Copy(ptr, data, 0, data.Length);
                return true;
            }
            finally { GlobalUnlock(handle); }
        }

        public bool TryWriteBytes(uint format, byte[] bytes)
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
    }
}
