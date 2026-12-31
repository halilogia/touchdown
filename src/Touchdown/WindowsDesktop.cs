using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace Touchdown;

/// <summary>What the desktop needs from the program's own window.</summary>
public interface IUserSurface
{
    Task<bool> AskAsync(string question, CancellationToken ct);
    /// <summary>Lets clicks fall through the bar until disposed, so the agent can reach what is under it but never the bar itself.</summary>
    IDisposable StepAside();
    void PointAt(int x, int y);
    void MovePointer(int x, int y) => PointAt(x, y);
    void Draw(Drawing drawing);
    void ClearDrawings();
}

/// <summary>The screen of this PC: looks, waits and acts on it across single or multiple monitors.</summary>
public sealed class WindowsDesktop(IUserSurface user, ActionSpeed speed = ActionSpeed.Balanced, string monitor = AppSettings.ActiveMonitor, bool fastCapture = false, bool privacyShield = true, bool borrowPointer = true) : IDesktop, IDisposable
{
    internal const int DefaultPictureWidth = 1568, FastPictureWidth = 1024;
    internal const long DefaultJpegQuality = 85L, FastJpegQuality = 75L;
    internal const int DefaultElementTimeoutMs = 900, FastElementTimeoutMs = 350;
    private const int LongestHold = 5000; // milliseconds a key or button may stay down
    private readonly Pace _pace = Pace.Of(speed);
    private static readonly ImageCodecInfo Jpeg = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);

    /// <summary>The screen as the model last saw it, the starting point for waiting.</summary>
    private Bitmap? _seen;
    private byte[]? _seenGrey;
    private ScreenView? _drawnOn;
    private Region? _pendingCloseUp;
    private Rectangle _bounds = System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
    private int? _monitorOverride;
    private readonly BorrowedPointer _borrowedPointer = new(
        () => Native.GetCursorPos(out var p) ? (p.X, p.Y) : (0, 0),
        (x, y) => Native.SetCursorPos(x, y));

    internal static (int Width, long JpegQuality, InterpolationMode Interpolation, int ElementTimeoutMs) CaptureProfile(bool fastCapture) =>
        fastCapture
            ? (FastPictureWidth, FastJpegQuality, InterpolationMode.Bilinear, FastElementTimeoutMs)
            : (DefaultPictureWidth, DefaultJpegQuality, InterpolationMode.HighQualityBicubic, DefaultElementTimeoutMs);

    internal static (TimeSpan Limit, TimeSpan Quiet, int IntervalMs) SettleTimings(ActionSpeed speed, bool fastCapture) => (speed, fastCapture) switch
    {
        (ActionSpeed.Fast, true) => (TimeSpan.FromMilliseconds(220), TimeSpan.FromMilliseconds(45), 25),
        (ActionSpeed.Fast, false) or (_, true) => (TimeSpan.FromMilliseconds(280), TimeSpan.FromMilliseconds(60), 30),
        (ActionSpeed.Deliberate, false) => (TimeSpan.FromMilliseconds(650), TimeSpan.FromMilliseconds(180), 50),
        _ => (TimeSpan.FromMilliseconds(450), TimeSpan.FromMilliseconds(100), 40)
    };

    internal static (TimeSpan PageRest, TimeSpan ReplyRest, int PageIntervalMs, int ReplyIntervalMs) WatchTimings(ActionSpeed speed, bool fastCapture) =>
        fastCapture || speed == ActionSpeed.Fast
            ? (TimeSpan.FromMilliseconds(350), TimeSpan.FromMilliseconds(160), 60, 50)
            : (TimeSpan.FromMilliseconds(600), TimeSpan.FromMilliseconds(250), 120, 80);

    public async Task<ScreenView> LookAsync(CancellationToken ct)
    {
        var window = Native.GetForegroundWindow();
        Point? activeCenter = window != IntPtr.Zero && !Native.IsOwnWindow(window) &&
            Native.GetWindowRect(window, out var r) && r.Right > r.Left && r.Bottom > r.Top
            ? new Point((r.Left + r.Right) / 2, (r.Top + r.Bottom) / 2)
            : null;
        Point? cursor = Native.GetCursorPos(out var cur) ? new Point(cur.X, cur.Y) : null;
        var all = Monitors.All();
        var current = Monitors.Resolve(all, monitor, _monitorOverride, activeCenter, cursor);
        _bounds = current.Bounds;

        var profile = CaptureProfile(fastCapture);
        double scale = Math.Min(1.0, (double)profile.Width / _bounds.Width);
        int width = (int)(_bounds.Width * scale), height = (int)(_bounds.Height * scale);
        var title = Native.WindowTitle(window);
        var processName = Native.ProcessName(window);
        if (privacyShield && PrivacyShield.IsProtectedWindow(processName, title))
        {
            _seen?.Dispose();
            _seen = null;
            _seenGrey = null;
            _pendingCloseUp = null;
            var redacted = PrivacyShield.CreateRedactedPlaceholderJpeg(width, height, $"{title} ({processName})");
            return new ScreenView(redacted, width, height, $"[PROTECTED] ({processName})", [], Monitors.Describe(all, current));
        }
        var elements = ElementReader.ReadAsync(window, width, height, scale, ct, _bounds.X, _bounds.Y, profile.ElementTimeoutMs);
        var passwordRectsTask = privacyShield ? ElementReader.PasswordRectsAsync(window, ct) : Task.FromResult<IReadOnlyList<Rectangle>>([]);
        _seen?.Dispose();
        _seenGrey = null;
        _seen = Capture(_bounds);
        var passwordRects = await passwordRectsTask;
        if (privacyShield && passwordRects.Count > 0)
            PrivacyShield.MaskRectangles(_seen, passwordRects, _bounds.Location);
        var picture = Picture(_seen, width, height, profile.JpegQuality, profile.Interpolation);
        byte[]? closeUpJpeg = null;
        Region? closeUpRegion = null;
        if (_pendingCloseUp is { } requested)
        {
            _pendingCloseUp = null;
            if (CloseUp.Crop(_seen, _bounds, requested, width, height) is { } crop)
                (closeUpJpeg, closeUpRegion) = crop;
        }
        return new ScreenView(picture, width, height, $"{title} ({processName})", await elements, Monitors.Describe(all, current), closeUpJpeg, closeUpRegion);
    }

    public async Task SettleAsync(CancellationToken ct)
    {
        var (limit, rest, intervalMs) = SettleTimings(speed, fastCapture);
        await ScreenWatch.WaitAsync(() => Grey(_bounds), limit, rest, ct, intervalMs: intervalMs, seen: Seen(_bounds));
        if (borrowPointer) _borrowedPointer.ScreenIsAtRest();
    }

    public Task<bool> WaitForChangeAsync(Region? region, ScreenView view, bool afterActions, bool forReply, TimeSpan limit, CancellationToken ct)
    {
        var area = OnScreen(region, view);
        var (pageRest, replyRest, pageIntervalMs, replyIntervalMs) = WatchTimings(speed, fastCapture);
        return afterActions && forReply
            ? ScreenWatch.WaitForReplyAsync(() => Grey(area), limit, replyRest, ct, Seen(area), intervalMs: replyIntervalMs)
            : ScreenWatch.WaitAsync(() => Grey(area), limit, afterActions ? pageRest : replyRest, ct, intervalMs: pageIntervalMs, seen: Seen(area));
    }

    public bool ChangedSinceLook(Region region, ScreenView view)
    {
        var area = OnScreen(region, view);
        return Seen(area) is { } seen && ScreenWatch.Differs(seen, Grey(area));
    }

    public bool TargetsChanged(IReadOnlyList<AgentAction> actions, ScreenView view)
    {
        foreach (var a in actions.Where(a => a.IsClick || a.Op == "drag"))
        {
            var element = view.Elements.FirstOrDefault(e => e.Id == a.Id);
            double x = element?.X ?? a.X, y = element?.Y ?? a.Y;
            var area = OnScreen(new Region(x - 20, y - 20, 40, 40), view);
            if (area != _bounds && Seen(area) is { } seen && ScreenWatch.Differs(seen, Grey(area), ScreenWatch.ReplacedCells)) return true;
        }
        return false;
    }

    private Rectangle OnScreen(Region? region, ScreenView view)
    {
        if (region is null) return _bounds;
        double back = (double)_bounds.Width / view.Width;
        var asked = new Rectangle(_bounds.X + (int)(region.X * back), _bounds.Y + (int)(region.Y * back), (int)(region.Width * back), (int)(region.Height * back));
        asked.Intersect(_bounds);
        return asked.Width >= 40 && asked.Height >= 40 ? asked : _bounds;
    }

    private byte[]? Seen(Rectangle area)
    {
        if (_seen is null || _seen.Size != _bounds.Size) return null;
        if (area == _bounds) return _seenGrey ??= Grey(_seen, new Rectangle(Point.Empty, _seen.Size));
        area.Offset(-_bounds.X, -_bounds.Y);
        return Grey(_seen, area);
    }

    public async Task<ActionResult> RunAsync(AgentAction action, ScreenView view, CancellationToken ct)
    {
        if (Drawing.IsKind(action.Op)) return Draw(action, view);
        if (action.Op == "clear") { user.ClearDrawings(); return new(true, ""); }
        if (action.Op == "closeup")
        {
            double cx = action.X, cy = action.Y;
            if (action.Id is int cid)
            {
                var el = view.Elements.FirstOrDefault(e => e.Id == cid);
                if (el is null) return new(false, $"there is no element {cid} in the current list");
                (cx, cy) = (el.X, el.Y);
            }
            if (cx < 0 || cy < 0 || cx >= view.Width || cy >= view.Height)
                return new(false, "the close-up point is outside the screenshot");
            double cw = action.X2 > cx ? action.X2 - cx : 0;
            double ch = action.Y2 > cy ? action.Y2 - cy : 0;
            _pendingCloseUp = new Region(cx, cy, cw, ch);
            return new(true, "close-up will appear on next screen");
        }
        if (action.Op == "monitor")
        {
            var all = Monitors.All();
            if (action.Amount < 1 || action.Amount > all.Count)
                return new(false, $"there are {all.Count} monitors (1 to {all.Count})");
            _monitorOverride = action.Amount;
            _bounds = all[action.Amount - 1].Bounds;
            return new(true, "");
        }
        if (action.Op == "pause")
        {
            await Task.Delay(Math.Clamp(action.Amount, 50, 3000), ct);
            return new(true, "");
        }
        if (action.Op == "open_url")
        {
            if (!SafetyRules.IsAllowedAddress(action.Text)) return new(false, "only http and https addresses can be opened");
            if (action.Risky && !await user.AskAsync(T("Şu adres açılsın mı?", "Open this address?") + $"\n{action.Text}", ct)) return Refused;
            Process.Start(new ProcessStartInfo(action.Text!) { UseShellExecute = true })?.Dispose();
            await Task.Delay(1200, ct);
            return new(true, "");
        }

        if ((action.Op is "type" or "key") && SafetyRules.IsTerminal(Native.ProcessName(Native.GetForegroundWindow())))
            return new(false, "typing into a terminal is not allowed");
        if ((action.Op is "type" or "key") && SafetyRules.IsPasswordManager(Native.ProcessName(Native.GetForegroundWindow())))
            return PasswordManager;
        if ((action.Op is "type" or "key") && Native.IsOwnWindow(Native.GetForegroundWindow()))
            return new(false, "no program is in front; click the window you want to type into first");

        return action.Op is "type" or "key" ? await KeyboardAsync(action, ct) : await MouseAsync(action, view, ct);
    }

    private ActionResult Draw(AgentAction action, ScreenView view)
    {
        double x = action.X, y = action.Y, x2 = action.X2, y2 = action.Y2;
        if (action.Id is int id)
        {
            var element = view.Elements.FirstOrDefault(e => e.Id == id);
            if (element is null) return new(false, $"there is no element {id} in the current list");
            if (action.Op == "arrow") (x2, y2) = (element.X, element.Y);
            else (x, y) = (element.X, element.Y);
        }
        bool Outside(double px, double py) => px < 0 || py < 0 || px > view.Width || py > view.Height;
        if (Outside(x, y) || (action.Op is "arrow" or "box" or "circle" && Outside(x2, y2))) return new(false, "the point is outside the screenshot");
        var text = (action.Text ?? "").Trim();
        if (text.Length == 0 && action.Op == "bubble") return new(false, "text is empty");
        double back = (double)_bounds.Width / view.Width;
        // New drawings replace those of an earlier turn. Otherwise they stay for their reading time, also while the work goes on.
        if (_drawnOn != view) user.ClearDrawings();
        _drawnOn = view;
        user.Draw(new Drawing(action.Op, _bounds.X + x * back, _bounds.Y + y * back, _bounds.X + x2 * back, _bounds.Y + y2 * back, text.Length > 600 ? text[..600] + "…" : text, action.Color));
        return new(true, "");
    }

    private static ActionResult PasswordManager => new(false, "this is a password manager; only the user works there");
    private static ActionResult Refused => new(false, "the user refused this step; do not try it again");

    private async Task<ActionResult> KeyboardAsync(AgentAction action, CancellationToken ct)
    {
        var text = action.Text ?? "";
        if (text.Length == 0) return new(false, "text is empty");
        var focused = await ElementReader.FocusedAsync(ct);

        var process = Native.ProcessName(Native.GetForegroundWindow());
        if (action.Op == "type")
        {
            if (focused?.Password == true) return new(false, "this is a password field; only the user types there");
            bool sends = text.Contains('\n') && SafetyRules.SendsOnEnter(focused?.Name);
            if ((action.Risky || sends) && !await user.AskAsync(T("Şu metin yazılsın mı?", "Type this text?") + $"\n{text}", ct)) return Refused;
            if (action.Amount > 0) await InputSender.PlayAsync(text, Math.Clamp(action.Amount, 30, 2000), ct);
            else
            {
                await InputSender.TypeAsync(text, _pace, ct, process, ElementReader.FocusedValueAsync);
                await Task.Delay(_pace.Of(40), ct);
            }
            return new(true, "");
        }

        if (SafetyRules.IsBlockedKey(text)) return new(false, "this shortcut is not allowed; open programs from the Start menu");
        if (InputSender.ParseKeys(text) is not { } keys) return new(false, $"unknown key {text}");
        bool enterSends = keys.Contains((ushort)0x0D) && SafetyRules.SendsOnEnter(focused?.Name);
        bool deletesFile = keys.Contains((ushort)0x2E) && Native.ProcessName(Native.GetForegroundWindow()).Equals("explorer", StringComparison.OrdinalIgnoreCase);
        if ((action.Risky || enterSends || deletesFile) && !await user.AskAsync(T($"\"{text}\" tuşuna basılsın mı?\nAlan: {focused?.Name}", $"Press \"{text}\"?\nField: {focused?.Name}"), ct)) return Refused;
        if (action.Amount > 0) await InputSender.HoldAsync(keys, () => Task.Delay(Math.Min(action.Amount, LongestHold), ct));
        else InputSender.Press(keys);
        await Task.Delay(_pace.Of(120), ct);
        return new(true, "");
    }

    private async Task<ActionResult> MouseAsync(AgentAction action, ScreenView view, CancellationToken ct)
    {
        double back = (double)_bounds.Width / view.Width;
        if (action.Op == "sketch")
        {
            if (string.IsNullOrWhiteSpace(action.Text)) return new(false, "sketch text is empty");
            bool boxed = action.X2 > action.X && action.Y2 > action.Y;
            if (boxed && (action.X < 0 || action.Y < 0 || action.X2 > view.Width || action.Y2 > view.Height))
                return new(false, "the sketch box is outside the screenshot");
            SvgPath.CanvasBox? box = boxed
                ? new(_bounds.X + action.X * back, _bounds.Y + action.Y * back, _bounds.X + action.X2 * back, _bounds.Y + action.Y2 * back)
                : null;
            int hatch = action.Amount > 0 ? Math.Clamp(action.Amount, 3, 24) : 0;
            var strokes = SvgPath.Parse(action.Text, box, _bounds.Left, _bounds.Top, _bounds.Right - 1, _bounds.Bottom - 1, back, hatchSpacingPx: hatch);
            if (strokes.Count == 0)
                return new(false, "sketch text is not a valid SVG path; use M, L, H, V, Q, T, C, S, A, Z commands");
            using (user.StepAside())
            {
                var first = strokes[0][0];
                if (SafetyRules.IsPasswordManager(Native.ProcessName(Native.WindowFromPoint(new() { X = first.X, Y = first.Y }))))
                    return PasswordManager;
            }
            using var sketchAside = user.StepAside();
            await InputSender.SketchAsync(strokes, _pace, ct, user.MovePointer, user.PointAt);
            await Task.Delay(_pace.Of(120), ct);
            return new(true, "");
        }

        double x = action.X, y = action.Y;
        string? listed = null;
        if (action.Id is int id)
        {
            var element = view.Elements.FirstOrDefault(e => e.Id == id);
            if (element is null) return new(false, $"there is no element {id} in the current list");
            (x, y, listed) = (element.X, element.Y, element.Name);
        }
        if (x < 0 || y < 0 || x >= view.Width || y >= view.Height) return new(false, "the point is outside the screenshot");

        int px = _bounds.X + (int)(x * back), py = _bounds.Y + (int)(y * back);
        ushort[] held = [];
        if (action.IsClick || action.Op == "drag")
        {
            // Models sometimes write the name of the button here, so anything but Shift, Ctrl and Alt is ignored.
            if (InputSender.ParseKeys(action.Text ?? "") is { } keys && keys.All(k => k is 0x10 or 0x11 or 0x12)) held = keys;
            string? name;
            using (user.StepAside())
            {
                if (SafetyRules.IsPasswordManager(Native.ProcessName(Native.WindowFromPoint(new() { X = px, Y = py })))) return PasswordManager;
                name = await ElementReader.NameAtAsync(px, py, ct) is { Length: > 0 } found ? found : listed;
            }
            bool risky = action.Risky || (action.Op != "right_click" && (SafetyRules.IsRiskyButton(name) || SafetyRules.IsRiskyButton(listed)));
            if (risky && !await user.AskAsync((string.IsNullOrEmpty(name) ? T("Adı okunamayan bu düğmeye tıklansın mı?", "Click this button without a readable name?") : T($"\"{name}\" düğmesine tıklansın mı?", $"Click \"{name}\"?")) + $"\n{T("Pencere", "Window")}: {view.Window}", ct)) return Refused;
        }

        using var aside = user.StepAside();
        if (borrowPointer) _borrowedPointer.Take();
        int leaveX = px, leaveY = py;
        switch (action.Op)
        {
            case "click" or "double_click" or "right_click" or "middle_click":
                await InputSender.HoldAsync(held, () => InputSender.ClickAsync(px, py, action.Op, Math.Clamp(action.Amount, 0, LongestHold), _pace, ct, user.MovePointer, user.PointAt));
                break;
            case "move": await InputSender.GlideAsync(px, py, _pace, ct, user.MovePointer); break;
            case "scroll": await InputSender.ScrollAsync(px, py, action.Amount, ct, user.MovePointer); break;
            case "drag":
                if (action.X2 < 0 || action.Y2 < 0 || action.X2 >= view.Width || action.Y2 >= view.Height) return new(false, "the drag ends outside the screenshot");
                leaveX = _bounds.X + (int)(action.X2 * back);
                leaveY = _bounds.Y + (int)(action.Y2 * back);
                await InputSender.HoldAsync(held, () => InputSender.DragAsync(px, py, leaveX, leaveY, _pace, ct, user.MovePointer, user.PointAt));
                break;
            default: return new(false, $"unknown op {action.Op}");
        }
        if (borrowPointer) _borrowedPointer.Leave(leaveX, leaveY, stays: action.Op == "move");
        await Task.Delay(_pace.Of(120), ct);
        return new(true, "");
    }

    private static byte[] Picture(Bitmap screen, int width, int height, long jpegQuality, InterpolationMode interpolation)
    {
        using var small = Shrink(screen, new Rectangle(Point.Empty, screen.Size), width, height, interpolation);
        using var stream = new MemoryStream();
        using var quality = new EncoderParameters(1);
        quality.Param[0] = new EncoderParameter(Encoder.Quality, jpegQuality);
        small.Save(stream, Jpeg, quality);
        return stream.ToArray();
    }

    private static Bitmap Capture(Rectangle area)
    {
        var full = new Bitmap(area.Width, area.Height, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(full);
        g.CopyFromScreen(area.Location, Point.Empty, area.Size);
        return full;
    }

    private static Bitmap Shrink(Bitmap full, Rectangle part, int width, int height, InterpolationMode mode)
    {
        // Without clamping, pixels next to the part bleed into its edge and look like a change.
        using var edges = new ImageAttributes();
        edges.SetWrapMode(WrapMode.TileFlipXY);
        using var cut = part.Size == full.Size ? null : full.Clone(part, full.PixelFormat);
        var small = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        using var draw = Graphics.FromImage(small);
        draw.InterpolationMode = mode;
        draw.DrawImage(cut ?? full, new Rectangle(0, 0, width, height), 0, 0, part.Width, part.Height, GraphicsUnit.Pixel, edges);
        return small;
    }

    private static byte[] Grey(Rectangle area)
    {
        using var now = Capture(area);
        return Grey(now, new Rectangle(Point.Empty, now.Size));
    }

    internal static byte[] Grey(Bitmap picture, Rectangle part)
    {
        using var small = Shrink(picture, part, ScreenWatch.GridWidth, ScreenWatch.GridHeight, InterpolationMode.HighQualityBilinear);
        var data = small.LockBits(new Rectangle(0, 0, small.Width, small.Height), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            var raw = new byte[data.Stride * small.Height];
            System.Runtime.InteropServices.Marshal.Copy(data.Scan0, raw, 0, raw.Length);
            var grey = new byte[small.Width * small.Height];
            for (int row = 0; row < small.Height; row++)
                for (int col = 0; col < small.Width; col++)
                {
                    int i = row * data.Stride + col * 3;
                    grey[row * small.Width + col] = (byte)((raw[i] + raw[i + 1] * 2 + raw[i + 2]) / 4);
                }
            return grey;
        }
        finally { small.UnlockBits(data); }
    }

    public void Dispose()
    {
        if (borrowPointer) _borrowedPointer.ScreenIsAtRest();
        _seen?.Dispose();
        _seen = null;
        _seenGrey = null;
    }
}
