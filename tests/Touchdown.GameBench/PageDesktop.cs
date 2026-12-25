using System.Drawing;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Touchdown.GameBench;

/// <summary>Stands in for <see cref="WindowsDesktop"/>: the page of a hidden Chrome is the whole screen. Timings follow <see cref="InputSender"/>.</summary>
internal sealed class PageDesktop(HiddenChrome chrome) : IDesktop
{
    private const int PictureQuality = 85, WatchQuality = 60, TargetSize = 40;
    private const string ReadButtons = """
        [...document.querySelectorAll('button')].filter(b => b.offsetParent).map(b => { const r = b.getBoundingClientRect(); return { name: b.innerText.trim(), x: Math.round(r.x + r.width / 2), y: Math.round(r.y + r.height / 2) }; })
          .filter(b => b.name && b.x >= 0 && b.y >= 0 && b.x < innerWidth && b.y < innerHeight)
        """;
    private static readonly Rectangle Screen = new(0, 0, HiddenChrome.Width, HiddenChrome.Height);
    private Bitmap? _seen;

    public async Task<ScreenView> LookAsync(CancellationToken ct)
    {
        var picture = await chrome.PictureAsync(PictureQuality);
        _seen?.Dispose();
        _seen = Read(picture);
        var buttons = await chrome.ReadAsync(ReadButtons);
        var elements = buttons.EnumerateArray().Select((b, i) => new ScreenElement(i + 1, "Button", b.GetProperty("name").GetString()!.Split('\n')[0], b.GetProperty("x").GetInt32(), b.GetProperty("y").GetInt32())).ToList();
        return new ScreenView(picture, Screen.Width, Screen.Height, "Skydive Game Bench - Chrome (chrome)", elements);
    }

    public Task SettleAsync(CancellationToken ct) => ScreenWatch.WaitAsync(() => Grey(Screen), TimeSpan.FromMilliseconds(900), TimeSpan.FromMilliseconds(300), ct);

    public Task<bool> WaitForChangeAsync(Region? region, ScreenView view, bool afterActions, bool forReply, TimeSpan limit, CancellationToken ct)
    {
        var area = OnScreen(region);
        var rest = TimeSpan.FromMilliseconds(400);
        return afterActions && forReply
            ? ScreenWatch.WaitForReplyAsync(() => Grey(area), limit, rest, ct, Seen(area))
            : ScreenWatch.WaitAsync(() => Grey(area), limit, afterActions ? TimeSpan.FromMilliseconds(1000) : rest, ct, seen: Seen(area));
    }

    public bool ChangedSinceLook(Region region, ScreenView view)
    {
        var area = OnScreen(region);
        return ScreenWatch.Differs(Seen(area), Grey(area));
    }

    public bool TargetsChanged(IReadOnlyList<AgentAction> actions, ScreenView view)
    {
        foreach (var action in actions.Where(a => a.Op is "click" or "double_click" or "right_click" or "drag"))
        {
            var (x, y) = Target(action, view);
            var area = OnScreen(new Region(x - TargetSize / 2, y - TargetSize / 2, TargetSize, TargetSize));
            if (area != Screen && ScreenWatch.Differs(Seen(area), Grey(area), ScreenWatch.ReplacedCells)) return true;
        }
        return false;
    }

    public async Task<ActionResult> RunAsync(AgentAction action, ScreenView view, CancellationToken ct)
    {
        if (Drawing.IsKind(action.Op) || action.Op == "clear") return new(true, "");
        switch (action.Op)
        {
            case "pause": await Task.Delay(Math.Clamp(action.Amount, 50, 3000), ct); return new(true, "");
            case "open_url": return new(false, "no other address can be opened here");
            case "type":
                if (string.IsNullOrEmpty(action.Text)) return new(false, "text is empty");
                await TypeAsync(action.Text, action.Amount, ct);
                return new(true, "");
            case "key":
                if (InputSender.ParseKeys(action.Text ?? "") is not { } keys) return new(false, $"unknown key {action.Text}");
                foreach (var key in keys) await KeyAsync(key, true);
                foreach (var key in keys.Reverse()) await KeyAsync(key, false);
                await Task.Delay(120, ct);
                return new(true, "");
        }
        return await MouseAsync(action, view, ct);
    }

    private async Task<ActionResult> MouseAsync(AgentAction action, ScreenView view, CancellationToken ct)
    {
        if (action.Id is int id && view.Elements.All(e => e.Id != id)) return new(false, $"there is no element {id} in the current list");
        var (x, y) = Target(action, view);
        if (!Screen.Contains((int)x, (int)y)) return new(false, "the point is outside the screenshot");
        switch (action.Op)
        {
            case "move": await MouseAsync("mouseMoved", x, y); break;
            case "scroll": await chrome.SendAsync("Input.dispatchMouseEvent", new() { ["type"] = "mouseWheel", ["x"] = x, ["y"] = y, ["deltaX"] = 0, ["deltaY"] = action.Amount * 100 }); break;
            case "click": await ClickAsync(x, y, "left", 1, ct); break;
            case "right_click": await ClickAsync(x, y, "right", 1, ct); break;
            case "double_click": await ClickAsync(x, y, "left", 2, ct); break;
            case "drag":
                if (!Screen.Contains((int)action.X2, (int)action.Y2)) return new(false, "the drag ends outside the screenshot");
                await DragAsync(x, y, action.X2, action.Y2, ct);
                break;
            default: return new(false, $"unknown op {action.Op}");
        }
        await Task.Delay(120, ct);
        return new(true, "");
    }

    private async Task ClickAsync(double x, double y, string button, int times, CancellationToken ct)
    {
        await MouseAsync("mouseMoved", x, y);
        await Task.Delay(40, ct);
        for (int i = 1; i <= times; i++)
        {
            await MouseAsync("mousePressed", x, y, button, i);
            await Task.Delay(35, CancellationToken.None);
            await MouseAsync("mouseReleased", x, y, button, i);
            if (i < times) await Task.Delay(60, ct);
        }
    }

    private async Task DragAsync(double x, double y, double x2, double y2, CancellationToken ct)
    {
        const int parts = 12;
        await MouseAsync("mouseMoved", x, y);
        await Task.Delay(60, ct);
        await MouseAsync("mousePressed", x, y, "left", 1);
        try
        {
            for (int i = 1; i <= parts; i++)
            {
                await Task.Delay(15, ct);
                await MouseAsync("mouseMoved", x + (x2 - x) * i / parts, y + (y2 - y) * i / parts, "left");
            }
            await Task.Delay(60, ct);
        }
        finally { await MouseAsync("mouseReleased", x2, y2, "left", 1); }
    }

    private Task MouseAsync(string type, double x, double y, string button = "none", int count = 0) =>
        chrome.SendAsync("Input.dispatchMouseEvent", new()
        {
            ["type"] = type, ["x"] = x, ["y"] = y, ["button"] = button, ["clickCount"] = count,
            ["buttons"] = type == "mouseReleased" || button == "none" ? 0 : button == "left" ? 1 : 2
        });

    private async Task TypeAsync(string text, int interval, CancellationToken ct)
    {
        foreach (var letter in text)
        {
            int pace = interval > 0 ? Math.Clamp(interval, 30, 2000) : 4;
            if (interval > 0 && letter == ' ') { await Task.Delay(pace, ct); continue; }
            var name = letter == '\n' ? "Enter" : letter.ToString();
            int code = letter == '\n' ? 0x0D : char.ToUpperInvariant(letter);
            await LetterAsync("keyDown", name, code, letter == '\n' ? "\r" : name);
            await Task.Delay(pace * 2 / 3, CancellationToken.None);
            await LetterAsync("keyUp", name, code, null);
            await Task.Delay(pace - pace * 2 / 3, ct);
        }
    }

    private Task KeyAsync(ushort code, bool down)
    {
        var name = code switch
        {
            0x25 => "ArrowLeft", 0x26 => "ArrowUp", 0x27 => "ArrowRight", 0x28 => "ArrowDown", 0x0D => "Enter", 0x1B => "Escape", 0x20 => " ",
            0x09 => "Tab", 0x08 => "Backspace", 0x2E => "Delete", 0x10 => "Shift", 0x11 => "Control", 0x12 => "Alt",
            _ => ((char)code).ToString().ToLowerInvariant()
        };
        return LetterAsync(down ? "keyDown" : "keyUp", name, code, down && name.Length == 1 ? name : down && code == 0x0D ? "\r" : null);
    }

    private Task LetterAsync(string type, string key, int code, string? text)
    {
        var physical = key.Length > 1 ? key : key == " " ? "Space" : char.IsAsciiLetter(key[0]) ? "Key" + char.ToUpperInvariant(key[0]) : char.IsAsciiDigit(key[0]) ? "Digit" + key : "";
        var parameters = new JsonObject { ["type"] = type, ["key"] = key, ["code"] = physical, ["windowsVirtualKeyCode"] = code };
        if (text is not null) parameters["text"] = text;
        return chrome.SendAsync("Input.dispatchKeyEvent", parameters);
    }

    private static (double X, double Y) Target(AgentAction action, ScreenView view) =>
        view.Elements.FirstOrDefault(e => e.Id == action.Id) is { } element ? (element.X, element.Y) : (action.X, action.Y);

    private static Rectangle OnScreen(Region? region)
    {
        if (region is null) return Screen;
        var asked = Rectangle.Intersect(Screen, new Rectangle((int)region.X, (int)region.Y, (int)region.Width, (int)region.Height));
        return asked.Width >= TargetSize && asked.Height >= TargetSize ? asked : Screen;
    }

    private byte[] Seen(Rectangle area) => WindowsDesktop.Grey(_seen!, area);

    // The shared watching code reads the screen synchronously; there is no UI thread here that could block.
    private byte[] Grey(Rectangle area)
    {
        using var now = Read(chrome.PictureAsync(WatchQuality).GetAwaiter().GetResult());
        return WindowsDesktop.Grey(now, area);
    }

    private static Bitmap Read(byte[] picture)
    {
        using var stream = new MemoryStream(picture);
        using var image = Image.FromStream(stream);
        return new Bitmap(image);
    }
}
