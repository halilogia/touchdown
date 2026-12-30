using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Touchdown.Watching;

/// <summary>
/// Win32 window enumeration, lifecycle helpers, and off-focus window capture using PrintWindow
/// with a CopyFromScreen fallback. Self-contained with zero coupling to <see cref="WindowsDesktop"/>.
/// </summary>
public static class WindowCapture
{
    private const uint PrintWindowRenderFullContent = 0x00000002;
    private const uint WmClose = 0x0010;
    private static readonly ImageCodecInfo JpegCodec =
        ImageCodecInfo.GetImageEncoders().First(codec => codec.FormatID == ImageFormat.Jpeg.Guid);

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    /// <summary>True when the window handle still refers to an existing window.</summary>
    public static bool IsAlive(IntPtr hwnd) => hwnd != IntPtr.Zero && IsWindow(hwnd);

    /// <summary>Requests that the window close gracefully via WM_CLOSE.</summary>
    public static bool CloseWindow(IntPtr hwnd) =>
        hwnd != IntPtr.Zero && PostMessage(hwnd, WmClose, IntPtr.Zero, IntPtr.Zero);

    /// <summary>
    /// Captures a single window into a grayscale diff grid and JPEG bytes.
    /// Returns <see cref="WindowSnapshot.Exists"/> = false when the window is closed,
    /// or <c>null</c> when capture is transiently unavailable (minimized, hidden, or empty bounds).
    /// </summary>
    public static WindowSnapshot? Capture(IntPtr hwnd, int maxWidth = 960, long jpegQuality = 75L)
    {
        if (!IsAlive(hwnd)) return new WindowSnapshot(false, [], []);
        if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) return null;
        if (!Native.GetWindowRect(hwnd, out var rect))
            return IsAlive(hwnd) ? null : new WindowSnapshot(false, [], []);

        int width = rect.Right - rect.Left;
        int height = rect.Bottom - rect.Top;
        if (width <= 0 || height <= 0) return null;

        try
        {
            using var frame = CaptureBitmap(hwnd, rect.Left, rect.Top, width, height);
            if (frame is null)
                return IsAlive(hwnd) ? null : new WindowSnapshot(false, [], []);

            int clampedMaxWidth = Math.Max(1, maxWidth);
            long clampedQuality = Math.Clamp(jpegQuality, 1L, 100L);
            double scale = Math.Min(1.0, (double)clampedMaxWidth / frame.Width);
            int targetWidth = Math.Max(1, (int)Math.Round(frame.Width * scale));
            int targetHeight = Math.Max(1, (int)Math.Round(frame.Height * scale));

            byte[] grey = BuildGreyGrid(frame);
            byte[] jpeg = EncodeJpeg(frame, targetWidth, targetHeight, clampedQuality);
            return new WindowSnapshot(true, grey, jpeg);
        }
        catch (Exception ex) when (ex is Win32Exception or ExternalException or ArgumentException)
        {
            return IsAlive(hwnd) ? null : new WindowSnapshot(false, [], []);
        }
    }

    /// <summary>Enumerates visible top-level windows with non-empty titles, excluding Touchdown's own PID.</summary>
    public static IReadOnlyList<WindowCandidate> ListVisibleWindows()
    {
        var results = new List<WindowCandidate>();
        int ownPid = Environment.ProcessId;

        EnumWindows((hwnd, _) =>
        {
            if (hwnd == IntPtr.Zero || !IsWindowVisible(hwnd)) return true;

            Native.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == ownPid) return true;

            string title = Native.WindowTitle(hwnd).Trim();
            if (title.Length == 0) return true;

            string processName = Native.ProcessName(hwnd);
            results.Add(new WindowCandidate(hwnd, title, processName));
            return true;
        }, IntPtr.Zero);

        return results;
    }

    /// <summary>Finds the best matching currently visible window for <paramref name="query"/>.</summary>
    public static WindowCandidate? FindBestWindow(string query) =>
        FindBestWindow(ListVisibleWindows(), query);

    /// <summary>
    /// Ranks candidates against <paramref name="query"/> using case-insensitive matching:
    /// exact &gt; prefix &gt; substring (preferring title over process name within each tier).
    /// </summary>
    public static WindowCandidate? FindBestWindow(IEnumerable<WindowCandidate> candidates, string query)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        if (string.IsNullOrWhiteSpace(query)) return null;

        string needle = query.Trim();
        WindowCandidate? best = null;
        int bestRank = int.MaxValue;
        int bestLength = int.MaxValue;

        foreach (var candidate in candidates)
        {
            var (rank, length) = ScoreCandidate(candidate, needle);
            if (rank < bestRank || (rank == bestRank && length < bestLength))
            {
                best = candidate;
                bestRank = rank;
                bestLength = length;
            }
        }

        return bestRank == int.MaxValue ? null : best;
    }

    private static (int Rank, int Length) ScoreCandidate(WindowCandidate candidate, string needle)
    {
        string title = candidate.Title ?? string.Empty;
        string process = candidate.ProcessName ?? string.Empty;

        int titleRank = MatchTier(title, needle);
        int processRank = MatchTier(process, needle);

        int rank = int.MaxValue;
        int length = int.MaxValue;

        if (titleRank != int.MaxValue)
        {
            rank = titleRank * 2;
            length = title.Length;
        }
        if (processRank != int.MaxValue && processRank * 2 + 1 < rank)
        {
            rank = processRank * 2 + 1;
            length = process.Length;
        }

        return (rank, length);
    }

    private static int MatchTier(string value, string needle)
    {
        if (value.Length == 0) return int.MaxValue;
        if (value.Equals(needle, StringComparison.OrdinalIgnoreCase)) return 0;
        if (value.StartsWith(needle, StringComparison.OrdinalIgnoreCase)) return 1;
        if (value.Contains(needle, StringComparison.OrdinalIgnoreCase)) return 2;
        return int.MaxValue;
    }

    private static Bitmap? CaptureBitmap(IntPtr hwnd, int left, int top, int width, int height)
    {
        var bitmap = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        bool printed;
        using (var graphics = Graphics.FromImage(bitmap))
        {
            IntPtr hdc = graphics.GetHdc();
            try
            {
                printed = PrintWindow(hwnd, hdc, PrintWindowRenderFullContent);
            }
            finally
            {
                graphics.ReleaseHdc(hdc);
            }
        }

        if (printed && !IsBlankBitmap(bitmap))
            return bitmap;

        try
        {
            using var fallbackGraphics = Graphics.FromImage(bitmap);
            fallbackGraphics.CopyFromScreen(left, top, 0, 0, new Size(width, height), CopyPixelOperation.SourceCopy);
            return bitmap;
        }
        catch (Exception ex) when (ex is Win32Exception or ExternalException or ArgumentException)
        {
            bitmap.Dispose();
            return null;
        }
    }

    private static bool IsBlankBitmap(Bitmap bitmap)
    {
        var bounds = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
        var data = bitmap.LockBits(bounds, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            int byteCount = Math.Abs(data.Stride) * bitmap.Height;
            var pixels = new byte[byteCount];
            Marshal.Copy(data.Scan0, pixels, 0, byteCount);

            byte b0 = pixels[0];
            byte g0 = pixels[1];
            byte r0 = pixels[2];

            for (int row = 0; row < bitmap.Height; row++)
            {
                int rowStart = row * data.Stride;
                for (int col = 0; col < bitmap.Width; col++)
                {
                    int i = rowStart + col * 3;
                    if (pixels[i] != b0 || pixels[i + 1] != g0 || pixels[i + 2] != r0)
                        return false;
                }
            }

            return true;
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

    private static byte[] BuildGreyGrid(Bitmap source)
    {
        using var small = Resize(source, ScreenWatch.GridWidth, ScreenWatch.GridHeight, InterpolationMode.HighQualityBilinear);
        var bounds = new Rectangle(0, 0, small.Width, small.Height);
        var data = small.LockBits(bounds, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            int byteCount = Math.Abs(data.Stride) * small.Height;
            var raw = new byte[byteCount];
            Marshal.Copy(data.Scan0, raw, 0, byteCount);

            var grey = new byte[small.Width * small.Height];
            for (int row = 0; row < small.Height; row++)
            {
                int rowStart = row * data.Stride;
                int greyRow = row * small.Width;
                for (int col = 0; col < small.Width; col++)
                {
                    int i = rowStart + col * 3;
                    grey[greyRow + col] = (byte)((raw[i] + raw[i + 1] * 2 + raw[i + 2]) / 4);
                }
            }

            return grey;
        }
        finally
        {
            small.UnlockBits(data);
        }
    }

    private static byte[] EncodeJpeg(Bitmap source, int width, int height, long quality)
    {
        using var resized = width == source.Width && height == source.Height
            ? null
            : Resize(source, width, height, InterpolationMode.HighQualityBicubic);
        using var stream = new MemoryStream();
        using var parameters = new EncoderParameters(1);
        parameters.Param[0] = new EncoderParameter(Encoder.Quality, quality);
        (resized ?? source).Save(stream, JpegCodec, parameters);
        return stream.ToArray();
    }

    private static Bitmap Resize(Bitmap source, int width, int height, InterpolationMode mode)
    {
        using var attributes = new ImageAttributes();
        attributes.SetWrapMode(WrapMode.TileFlipXY);
        var target = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        using var graphics = Graphics.FromImage(target);
        graphics.InterpolationMode = mode;
        graphics.DrawImage(
            source,
            new Rectangle(0, 0, width, height),
            0,
            0,
            source.Width,
            source.Height,
            GraphicsUnit.Pixel,
            attributes);
        return target;
    }
}
