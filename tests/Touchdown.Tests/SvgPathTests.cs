using System.Text.Json;
using NUnit.Framework;

namespace Touchdown.Tests;

public class SvgPathTests
{
    [Test]
    public void StraightLinesAndClose_ProduceSingleClosedStroke()
    {
        var box = new SvgPath.CanvasBox(100, 100, 300, 300);
        var strokes = SvgPath.Parse("M 10,10 H 90 V 90 L 10,90 Z", box, 0, 0, 1919, 1079);
        Assert.That(strokes, Has.Count.EqualTo(1));
        Assert.That(strokes[0][0], Is.EqualTo((120, 120)));
        Assert.That(strokes[0][^1], Is.EqualTo((120, 120)));
        Assert.That(strokes[0].Count, Is.GreaterThan(20), "long edges should be subdivided for smooth WinUI 3 ink");
    }

    [Test]
    public void MultiSubpathAndRelativeCommands_LiftPenBetweenMCommands()
    {
        var box = new SvgPath.CanvasBox(0, 0, 100, 100);
        var strokes = SvgPath.Parse("M 10,10 l 20,0 m 20,20 v 30", box, 0, 0, 500, 500);
        Assert.That(strokes, Has.Count.EqualTo(2));
        Assert.That(strokes[0][0], Is.EqualTo((10, 10)));
        Assert.That(strokes[0][^1], Is.EqualTo((30, 10)));
        Assert.That(strokes[1][0], Is.EqualTo((50, 30)));
        Assert.That(strokes[1][^1], Is.EqualTo((50, 60)));
    }

    [Test]
    public void CubicAndSmoothCubic_SampleSmoothCurves()
    {
        var box = new SvgPath.CanvasBox(0, 0, 200, 200);
        var strokes = SvgPath.Parse("M 10,50 C 30,10 50,10 50,50 S 70,90 90,50", box, 0, 0, 1000, 1000);
        Assert.That(strokes, Has.Count.EqualTo(1));
        Assert.That(strokes[0][0], Is.EqualTo((20, 100)));
        Assert.That(strokes[0][^1], Is.EqualTo((180, 100)));
        Assert.That(strokes[0].Any(p => p.Y < 70), Is.True, "first arch should curve upward");
        Assert.That(strokes[0].Any(p => p.Y > 130), Is.True, "reflected S arch should curve downward");
    }

    [Test]
    public void QuadraticAndSmoothQuadratic_ReflectControlPoint()
    {
        var box = new SvgPath.CanvasBox(0, 0, 200, 200);
        var strokes = SvgPath.Parse("M 10,50 Q 30,10 50,50 T 90,50", box, 0, 0, 1000, 1000);
        Assert.That(strokes, Has.Count.EqualTo(1));
        Assert.That(strokes[0][0], Is.EqualTo((20, 100)));
        Assert.That(strokes[0][^1], Is.EqualTo((180, 100)));
        Assert.That(strokes[0].Any(p => p.Y < 75), Is.True);
        Assert.That(strokes[0].Any(p => p.Y > 125), Is.True);
    }

    [Test]
    public void EllipticalArc_ParsesCompactFlagsAndPreservesAspectRatioInPortraitBox()
    {
        // Portrait Paint canvas (357x480): a circle of radius 20 in 0..100 must remain round (equal X and Y span).
        var box = new SvgPath.CanvasBox(460, 210, 817, 690);
        var strokes = SvgPath.Parse("M 30,50 A 20,20 0 11 70,50 A 20,20 0 11 30,50", box, 0, 0, 1919, 1079);
        Assert.That(strokes, Has.Count.EqualTo(1));
        int spanX = strokes[0].Max(p => p.X) - strokes[0].Min(p => p.X);
        int spanY = strokes[0].Max(p => p.Y) - strokes[0].Min(p => p.Y);
        Assert.That(Math.Abs(spanX - spanY), Is.LessThanOrEqualTo(3), $"circle distorted: spanX={spanX}, spanY={spanY}");
        Assert.That(strokes[0].All(p => p.X is >= 460 and <= 817 && p.Y is >= 210 and <= 690), Is.True);
    }

    [Test]
    public void OutOfRangeCoordinates_AreClampedInsideCanvasBox()
    {
        var box = new SvgPath.CanvasBox(200, 200, 400, 400);
        var strokes = SvgPath.Parse("M -50,-50 L 150,150", box, 0, 0, 1919, 1079);
        Assert.That(strokes, Has.Count.EqualTo(1));
        Assert.That(strokes[0].All(p => p.X is >= 200 and <= 400 && p.Y is >= 200 and <= 400), Is.True);
    }

    [Test]
    public void SinglePointMove_ProducesDotStroke_AndEmptyReturnsEmpty()
    {
        var box = new SvgPath.CanvasBox(0, 0, 100, 100);
        var dot = SvgPath.Parse("M 50,50", box, 0, 0, 500, 500);
        Assert.That(dot, Has.Count.EqualTo(1));
        Assert.That(dot[0], Is.EqualTo(new[] { (50, 50) }));

        Assert.That(SvgPath.Parse("", box, 0, 0, 500, 500), Is.Empty);
        Assert.That(SvgPath.Parse("not a path", box, 0, 0, 500, 500), Is.Empty);
    }

    [Test]
    public void NormalizeAbsolute_MapsVirtualDesktopCornersCorrectly()
    {
        Assert.That(InputSender.NormalizeAbsolute(0, 0, 0, 0, 1920, 1080), Is.EqualTo((0, 0)));
        Assert.That(InputSender.NormalizeAbsolute(1919, 1079, 0, 0, 1920, 1080), Is.EqualTo((65535, 65535)));
        // Secondary monitor to the left: vLeft = -1920, total width = 3840 -> x=0 is the midpoint (~32776)
        var (dx, dy) = InputSender.NormalizeAbsolute(-1920, 0, -1920, 0, 3840, 1080);
        Assert.That((dx, dy), Is.EqualTo((0, 0)));
    }

    [Test]
    public void PlanReader_ReadsSketchAction_AndRejectsEmptySketchText()
    {
        using var okDoc = JsonDocument.Parse("""
            {"observation":"canvas ready","status":"continue","actions":[
              {"op":"sketch","x":470,"y":220,"x2":805,"y2":675,"text":"M 20,20 C 40,10 60,10 80,20"}
            ]}
            """);
        var plan = PlanReader.ReadPlan(okDoc.RootElement);
        Assert.That(plan.Actions, Has.Count.EqualTo(1));
        Assert.That(plan.Actions[0].Op, Is.EqualTo("sketch"));
        Assert.That(plan.Actions[0].X2, Is.EqualTo(805));
        Assert.That(plan.Actions[0].Text, Does.StartWith("M 20,20"));

        using var badDoc = JsonDocument.Parse("""
            {"observation":"bad","status":"continue","actions":[
              {"op":"sketch","x":470,"y":220,"x2":805,"y2":675,"text":""}
            ]}
            """);
        Assert.Throws<FormatException>(() => PlanReader.ReadPlan(badDoc.RootElement));
    }

    [Test]
    public void ClosedShape_WithHatchFill_GeneratesInteriorAlternatingBrushStrokes()
    {
        var box = new SvgPath.CanvasBox(0, 0, 200, 200);
        var strokes = SvgPath.Parse("M 20,20 H 80 V 80 H 20 Z", box, 0, 0, 500, 500, hatchSpacingPx: 8);
        // 1 outline + ~15 horizontal scanlines inside [40..160]
        Assert.That(strokes.Count, Is.GreaterThanOrEqualTo(12));
        var fills = strokes.Skip(1).ToList();
        Assert.That(fills.All(s => s.All(p => p.X is > 40 and < 160 && p.Y is > 40 and < 160)), Is.True);
        // Consecutive rows alternate direction (serpentine brushwork)
        Assert.That(fills[0][0].X < fills[0][^1].X, Is.True);
        Assert.That(fills[1][0].X > fills[1][^1].X, Is.True);
    }

    [Test]
    public void ConcaveClosedShape_WithHatchFill_SplitsScanlinesAcrossGap()
    {
        // U-shape: left pillar x=[10..30], right pillar x=[70..90], bottom bar y=[70..90]
        var box = new SvgPath.CanvasBox(0, 0, 100, 100);
        var strokes = SvgPath.Parse("M 10,10 H 30 V 70 H 70 V 10 H 90 V 90 H 10 Z", box, 0, 0, 500, 500, hatchSpacingPx: 10);
        var fills = strokes.Skip(1).ToList();
        // Rows crossing the top notch (y < 70) must produce 2 separate spans on the same y
        var notchRows = fills.Where(s => s[0].Y < 65).GroupBy(s => s[0].Y).ToList();
        Assert.That(notchRows, Is.Not.Empty);
        Assert.That(notchRows.All(g => g.Count() == 2), Is.True, "concave notch must split into left and right fills");
    }

    [Test]
    public void OpenStroke_WithHatchFill_DoesNotGenerateFillStrokes()
    {
        var box = new SvgPath.CanvasBox(0, 0, 200, 200);
        var strokes = SvgPath.Parse("M 10,10 L 90,90", box, 0, 0, 500, 500, hatchSpacingPx: 6);
        Assert.That(strokes, Has.Count.EqualTo(1));
    }

    [Test]
    public void EffortPolicy_StaysAtMedium_WhenSketchMarksNextHard()
    {
        var policy = new EffortPolicy(quickSteps: true);
        policy.Record("low", madeProgress: true, nextIsHard: true, nextNeedsThought: true);
        Assert.That(policy.Next, Is.EqualTo("medium"));
    }
}
