using System.Drawing;
using System.Text.Json;
using NUnit.Framework;

namespace Touchdown.Tests;

public class MonitorTests
{
    private static readonly DisplayMonitor[] ThreeMonitors =
    [
        new(1, @"\\.\DISPLAY1", new Rectangle(0, 0, 1920, 1080), new Rectangle(0, 0, 1920, 1040), Primary: true),
        new(2, @"\\.\DISPLAY2", new Rectangle(-1920, 0, 1920, 1080), new Rectangle(-1920, 0, 1920, 1040), Primary: false),
        new(3, @"\\.\DISPLAY3", new Rectangle(1920, 0, 2560, 1440), new Rectangle(1920, 0, 2560, 1400), Primary: false)
    ];

    [Test]
    public void Resolve_ActiveMode_FollowsForegroundWindow_ThenCursor_ThenPrimary()
    {
        var right = Monitors.Resolve(ThreeMonitors, AppSettings.ActiveMonitor, null, new Point(2500, 600), new Point(100, 100));
        Assert.That(right.Index, Is.EqualTo(3));

        var left = Monitors.Resolve(ThreeMonitors, AppSettings.ActiveMonitor, null, new Point(-900, 400), new Point(100, 100));
        Assert.That(left.Index, Is.EqualTo(2));

        var fromCursor = Monitors.Resolve(ThreeMonitors, AppSettings.ActiveMonitor, null, null, new Point(-500, 300));
        Assert.That(fromCursor.Index, Is.EqualTo(2));

        var fallback = Monitors.Resolve(ThreeMonitors, AppSettings.ActiveMonitor, null, null, null);
        Assert.That(fallback.Index, Is.EqualTo(1));
    }

    [Test]
    public void Resolve_PinnedDeviceAndOverride_WorkAndFallbackWhenUnplugged()
    {
        var pinned = Monitors.Resolve(ThreeMonitors, @"\\.\DISPLAY3", null, new Point(100, 100), new Point(100, 100));
        Assert.That(pinned.Index, Is.EqualTo(3));

        var unplugged = Monitors.Resolve(ThreeMonitors, @"\\.\DISPLAY9", null, new Point(2500, 600), new Point(2500, 600));
        Assert.That(unplugged.Index, Is.EqualTo(1));

        var primary = Monitors.Resolve(ThreeMonitors, AppSettings.PrimaryMonitor, null, new Point(2500, 600), new Point(2500, 600));
        Assert.That(primary.Index, Is.EqualTo(1));

        var overridden = Monitors.Resolve(ThreeMonitors, AppSettings.PrimaryMonitor, overrideIndex: 2, new Point(100, 100), new Point(100, 100));
        Assert.That(overridden.Index, Is.EqualTo(2));
    }

    [Test]
    public void Describe_IsEmptyForSingleMonitor_AndListsAllForMultiMonitor()
    {
        Assert.That(Monitors.Describe([ThreeMonitors[0]], ThreeMonitors[0]), Is.EqualTo(""));
        var desc = Monitors.Describe(ThreeMonitors, ThreeMonitors[2]);
        Assert.That(desc, Is.EqualTo("1: 1920x1080 primary, 2: 1920x1080, 3: 2560x1440 (showing)"));
    }

    [Test]
    public void ElementReader_ToViewPoint_SubtractsMonitorOrigin()
    {
        // Right monitor at X=1920, width=2560, scaled by 0.5 to 1280
        var (x1, y1) = ElementReader.ToViewPoint(2120, 200, 100, 40, screenX: 1920, screenY: 0, scale: 0.5);
        Assert.That((x1, y1), Is.EqualTo((125, 110)));

        // Left monitor at X=-1920, width=1920, scaled by 0.5
        var (x2, y2) = ElementReader.ToViewPoint(-1720, 100, 80, 40, screenX: -1920, screenY: 0, scale: 0.5);
        Assert.That((x2, y2), Is.EqualTo((120, 60)));
    }

    [Test]
    public void PlanReader_ReadsMonitorAction_AndRejectsMissingAmount()
    {
        using var okDoc = JsonDocument.Parse("""
            {"observation":"switching screen","status":"continue","actions":[{"op":"monitor","amount":2}]}
            """);
        var plan = PlanReader.ReadPlan(okDoc.RootElement);
        Assert.That(plan.Actions, Has.Count.EqualTo(1));
        Assert.That(plan.Actions[0].Op, Is.EqualTo("monitor"));
        Assert.That(plan.Actions[0].Amount, Is.EqualTo(2));

        using var badDoc = JsonDocument.Parse("""
            {"observation":"missing amount","status":"continue","actions":[{"op":"monitor"}]}
            """);
        Assert.Throws<FormatException>(() => PlanReader.ReadPlan(badDoc.RootElement));
    }
}
