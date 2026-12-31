using System.Drawing;
using System.Drawing.Imaging;
using System.Text.Json;

namespace Touchdown.Tests;

public class SpeedVisionTests
{
    // ---------- StreamingActionScanner ----------

    [Test]
    public void Scanner_EmitsEachActionAsItsClosingBraceArrives()
    {
        var scanner = new StreamingActionScanner();
        var emitted = new List<AgentAction>();

        scanner.Feed("{\"observation\":\"ok\",\"actions\":[{\"op\":\"click\",\"id\":3,\"why\":\"open\"}", a => emitted.Add(a));
        Assert.That(emitted, Has.Count.EqualTo(1));
        Assert.That(emitted[0].Op, Is.EqualTo("click"));
        Assert.That(emitted[0].Id, Is.EqualTo(3));
        Assert.That(emitted[0].Why, Is.EqualTo("open"));
        Assert.That(scanner.EmittedCount, Is.EqualTo(1));

        scanner.Feed(",{\"op\":\"type\",\"text\":\"hello } world\",\"risky\":true}", a => emitted.Add(a));
        Assert.That(emitted, Has.Count.EqualTo(2));
        Assert.That(emitted[1].Op, Is.EqualTo("type"));
        Assert.That(emitted[1].Text, Is.EqualTo("hello } world"));
        Assert.That(emitted[1].Risky, Is.True);
        Assert.That(scanner.EmittedCount, Is.EqualTo(2));

        scanner.Feed("],\"status\":\"continue\"}", a => emitted.Add(a));
        Assert.That(emitted, Has.Count.EqualTo(2));
    }

    [Test]
    public void Scanner_HandlesSingleCharacterChunksAndReset()
    {
        const string payload = """{"observation":"notes \"actions\":[{\"op\":\"clear\"}]","actions":[{"op":"click","x":120.5,"y":240,"color":"red"},{"op":"scroll","amount":-3}],"status":"continue"}""";
        var scanner = new StreamingActionScanner();
        var emitted = new List<AgentAction>();

        foreach (char ch in payload)
            scanner.Feed(ch.ToString(), a => emitted.Add(a));

        Assert.That(emitted, Has.Count.EqualTo(2));
        Assert.That(emitted[0], Is.EqualTo(new AgentAction("click", X: 120.5, Y: 240, Text: "", Why: "", Color: "red")));
        Assert.That(emitted[1].Op, Is.EqualTo("scroll"));
        Assert.That(emitted[1].Amount, Is.EqualTo(-3));

        scanner.Reset();
        Assert.That(scanner.EmittedCount, Is.EqualTo(0));
        emitted.Clear();
        scanner.Feed("""{"actions":[{"op":"key","text":"enter"}]}""", a => emitted.Add(a));
        Assert.That(emitted, Has.Count.EqualTo(1));
        Assert.That(scanner.EmittedCount, Is.EqualTo(1));
    }

    [Test]
    public void Scanner_HaltsOnFirstInvalidOrTargetlessAction()
    {
        const string payload = """{"actions":[{"op":"key","text":"tab"},{"op":"click"},{"op":"key","text":"enter"}]}""";
        var scanner = new StreamingActionScanner();
        var emitted = new List<AgentAction>();

        scanner.Feed(payload, a => emitted.Add(a));

        Assert.That(emitted, Has.Count.EqualTo(1));
        Assert.That(emitted[0].Op, Is.EqualTo("key"));
        Assert.That(emitted[0].Text, Is.EqualTo("tab"));
        Assert.That(scanner.EmittedCount, Is.EqualTo(1));
    }

    [Test]
    public void Scanner_RejectsMalformedJsonAndCapsBuffer()
    {
        var scanner = new StreamingActionScanner();
        var emitted = new List<AgentAction>();

        scanner.Feed("""{"actions":[{"op":"click","id":1},{bad json},{"op":"key","text":"enter"}]}""", a => emitted.Add(a));
        Assert.That(emitted, Has.Count.EqualTo(1));
        Assert.That(scanner.EmittedCount, Is.EqualTo(1));

        scanner.Reset();
        emitted.Clear();
        scanner.Feed("""{"actions":[{"op":"type","text":""" + "\"" + new string('a', StreamingActionScanner.MaxActionBufferChars + 10) + "\"" + """},{"op":"key","text":"enter"}]}""", a => emitted.Add(a));
        Assert.That(emitted, Is.Empty);
        Assert.That(scanner.EmittedCount, Is.EqualTo(0));
    }

    // ---------- ToolCallRepair ----------

    [Test]
    public void Repair_StripsFencesAndProse_UnwrapsSingleAction_CoercesTypes()
    {
        const string raw = """
            Here is the plan:
            ```json
            {"observation":"ok","status":"continue","next_is_hard":"true","max_wait_seconds":"12","actions":{"op":"Double-Click","x":"12.5","y":"240","id":"4","amount":"-2","risky":"false"}}
            ```
            Done.
            """;

        string repaired = ToolCallRepair.Repair(raw);
        using var doc = JsonDocument.Parse(repaired);
        var root = doc.RootElement;

        Assert.That(root.GetProperty("next_is_hard").GetBoolean(), Is.True);
        Assert.That(root.GetProperty("max_wait_seconds").GetInt32(), Is.EqualTo(12));
        var actions = root.GetProperty("actions");
        Assert.That(actions.ValueKind, Is.EqualTo(JsonValueKind.Array));
        Assert.That(actions.GetArrayLength(), Is.EqualTo(1));

        var action = actions[0];
        Assert.That(action.GetProperty("op").GetString(), Is.EqualTo("double_click"));
        Assert.That(action.GetProperty("x").GetDouble(), Is.EqualTo(12.5));
        Assert.That(action.GetProperty("y").GetDouble(), Is.EqualTo(240));
        Assert.That(action.GetProperty("id").GetInt32(), Is.EqualTo(4));
        Assert.That(action.GetProperty("amount").GetInt32(), Is.EqualTo(-2));
        Assert.That(action.GetProperty("risky").GetBoolean(), Is.False);
    }

    [Test]
    public void Repair_FixesOneEditTypos_ButNeverMapsToOpenUrl()
    {
        const string raw = """{"actions":[{"op":"clikc","id":1},{"op":"scrol","amount":2},{"op":"opne_url","text":"https://example.com"},{"op":"open_ulr","text":"https://example.com"}]}""";

        string repaired = ToolCallRepair.Repair(raw);
        using var doc = JsonDocument.Parse(repaired);
        var actions = doc.RootElement.GetProperty("actions");

        Assert.That(actions[0].GetProperty("op").GetString(), Is.EqualTo("click"));
        Assert.That(actions[1].GetProperty("op").GetString(), Is.EqualTo("scroll"));
        Assert.That(actions[2].GetProperty("op").GetString(), Is.EqualTo("opne_url"));
        Assert.That(actions[3].GetProperty("op").GetString(), Is.EqualTo("open_ulr"));
    }

    [Test]
    public void Repair_ReturnsOriginalStringWhenUnparseable()
    {
        const string broken = "not json at all { broken";
        Assert.That(ToolCallRepair.Repair(broken), Is.EqualTo(broken));
        Assert.That(ToolCallRepair.Repair(""), Is.EqualTo(""));
    }

    [Test]
    public void Repair_CoercesCompleteBooleanForVerdict()
    {
        string repaired = ToolCallRepair.Repair("""{"complete":"false","missing":"step 2"}""");
        using var doc = JsonDocument.Parse(repaired);
        Assert.That(doc.RootElement.GetProperty("complete").GetBoolean(), Is.False);
    }

    // ---------- CloseUp ----------

    [Test]
    public void CloseUp_ComputeCropRect_EnforcesMinSizeDefaultAndClamping()
    {
        var capture = new Size(1920, 1080);

        // Point-only uses 640x360 default + 10% margin (768x432).
        var pointCrop = CloseUp.ComputeCropRect(new Region(640, 360, 0, 0), capture, 1280, 720);
        Assert.That(pointCrop.Width, Is.EqualTo(768));
        Assert.That(pointCrop.Height, Is.EqualTo(432));
        Assert.That(pointCrop.X + pointCrop.Width / 2, Is.EqualTo(960).Within(1));
        Assert.That(pointCrop.Y + pointCrop.Height / 2, Is.EqualTo(540).Within(1));

        // Tiny region expands to min 240x135 and clamps at top-left edge.
        var tinyCorner = CloseUp.ComputeCropRect(new Region(2, 2, 10, 10), capture, 1280, 720);
        Assert.That(tinyCorner.X, Is.EqualTo(0));
        Assert.That(tinyCorner.Y, Is.EqualTo(0));
        Assert.That(tinyCorner.Width, Is.GreaterThanOrEqualTo(240));
        Assert.That(tinyCorner.Height, Is.GreaterThanOrEqualTo(135));

        // Huge region clamps to capture bounds.
        var huge = CloseUp.ComputeCropRect(new Region(0, 0, 2000, 1500), capture, 1280, 720);
        Assert.That(huge, Is.EqualTo(new Rectangle(0, 0, 1920, 1080)));
    }

    [Test]
    public void CloseUp_Crop_EncodesJpegUpscaledAndReturnsViewRegion()
    {
        using var full = new Bitmap(1920, 1080, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(full))
            g.Clear(Color.SteelBlue);

        var result = CloseUp.Crop(full, new Rectangle(0, 0, 1920, 1080), new Region(100, 100, 120, 80), 1280, 720);
        Assert.That(result, Is.Not.Null);

        var (jpeg, viewRegion) = result!.Value;
        Assert.That(jpeg.Length, Is.GreaterThan(100));
        Assert.That(jpeg[0], Is.EqualTo(0xFF));
        Assert.That(jpeg[1], Is.EqualTo(0xD8));

        using var ms = new MemoryStream(jpeg);
        using var decoded = new Bitmap(ms);
        Assert.That(decoded.Width, Is.LessThanOrEqualTo(1280));
        Assert.That(decoded.Width, Is.GreaterThan(200));
        Assert.That(viewRegion.Width, Is.GreaterThan(120));
        Assert.That(viewRegion.Height, Is.GreaterThan(80));
        Assert.That(viewRegion.X, Is.InRange(0, 1280));
        Assert.That(viewRegion.Y, Is.InRange(0, 720));
    }

    [Test]
    public void CloseUp_ChooseTickStep_PicksReadableIntervals()
    {
        Assert.That(CloseUp.ChooseTickStep(50), Is.EqualTo(10));
        Assert.That(CloseUp.ChooseTickStep(144), Is.EqualTo(20));
        Assert.That(CloseUp.ChooseTickStep(256), Is.EqualTo(50));
        Assert.That(CloseUp.ChooseTickStep(640), Is.EqualTo(100));
        Assert.That(CloseUp.ChooseTickStep(1280), Is.EqualTo(200));
    }

    [Test]
    public void CloseUp_Crop_DrawsDarkCoordinateRulerOutsideImageWithoutExceedingMaxWidth()
    {
        using var full = new Bitmap(1920, 1080, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(full))
            g.Clear(Color.SteelBlue);

        var result = CloseUp.Crop(full, new Rectangle(0, 0, 1920, 1080), new Region(640, 360, 0, 0), 1280, 720);
        Assert.That(result, Is.Not.Null);

        using var ms = new MemoryStream(result!.Value.Jpeg);
        using var decoded = new Bitmap(ms);
        Assert.That(decoded.Width, Is.LessThanOrEqualTo(1280));

        var rulerCorner = decoded.GetPixel(1, 1);
        Assert.That(rulerCorner.R, Is.LessThan(40));
        Assert.That(rulerCorner.G, Is.LessThan(40));
        Assert.That(rulerCorner.B, Is.LessThan(45));

        var interior = decoded.GetPixel(CloseUp.RulerLeftPx + 30, CloseUp.RulerTopPx + 30);
        Assert.That(Math.Abs(interior.R - Color.SteelBlue.R), Is.LessThan(25));
        Assert.That(Math.Abs(interior.G - Color.SteelBlue.G), Is.LessThan(25));
        Assert.That(Math.Abs(interior.B - Color.SteelBlue.B), Is.LessThan(25));
    }

    // ---------- DoneGate ----------

    [Test]
    public void DoneGate_BaselineDoesNotFlag_NewCommitButtonFlagsOnce()
    {
        var gate = new DoneGate();
        var initial = new List<ScreenElement>
        {
            new(1, "Button", "Confirm", 100, 100),
            new(2, "Button", "Cancel", 200, 100)
        };

        gate.Saw(initial);
        Assert.That(gate.CheckLeftUnpressed(initial), Is.Null);

        var withSend = new List<ScreenElement>(initial)
        {
            new(3, "Button", "Gönder", 300, 100)
        };

        string? hint = gate.CheckLeftUnpressed(withSend);
        Assert.That(hint, Is.Not.Null);
        Assert.That(hint, Does.Contain("Gönder"));

        // Second check must not re-raise the same button title.
        Assert.That(gate.CheckLeftUnpressed(withSend), Is.Null);
    }

    [Test]
    public void DoneGate_PressedButtonIsNotFlagged()
    {
        var gate = new DoneGate();
        var before = new List<ScreenElement> { new(1, "Button", "Next", 100, 100) };
        var buy = new ScreenElement(2, "Button", "Satın Al", 200, 100);
        var after = new List<ScreenElement> { before[0], buy };

        gate.Saw(before);
        gate.Saw(after);
        gate.Pressed([buy]);

        Assert.That(gate.CheckLeftUnpressed(after), Is.Null);
    }

    [Test]
    public void DoneGate_AvoidsFalsePositivesAndLargeWindowSwitches()
    {
        var gate = new DoneGate();
        gate.Saw([new ScreenElement(1, "Button", "Home", 10, 10)]);

        var benign = new List<ScreenElement>
        {
            new(1, "Button", "Home", 10, 10),
            new(2, "Button", "Book flight", 50, 10),
            new(3, "Button", "Display settings", 100, 10),
            new(4, "Button", "Goodbye", 150, 10),
            new(5, "Text", "Confirm", 200, 10)
        };
        Assert.That(gate.CheckLeftUnpressed(benign), Is.Null);

        // > 6 new buttons looks like switching to a new window, not a confirm dialog.
        var manyButtons = new List<ScreenElement>
        {
            new(1, "Button", "B1", 10, 10),
            new(2, "Button", "B2", 20, 10),
            new(3, "Button", "B3", 30, 10),
            new(4, "Button", "B4", 40, 10),
            new(5, "Button", "B5", 50, 10),
            new(6, "Button", "B6", 60, 10),
            new(7, "Button", "Delete", 70, 10)
        };
        Assert.That(gate.CheckLeftUnpressed(manyButtons), Is.Null);
    }
}
