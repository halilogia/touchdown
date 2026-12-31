using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace Touchdown.Bench;

/// <summary>Evaluates Touchdown's visual grounding accuracy on static high-resolution screenshots.</summary>
public static class GroundingRunner
{
    private const long JpegQuality = 85L;

    private static readonly ImageCodecInfo JpegCodec =
        ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);

    /// <summary>Computes screenshot dimensions matching <see cref="WindowsDesktop.LookAsync"/> scaling.</summary>
    public static (int Width, int Height) ScaleViewSize(int origWidth, int origHeight, int maxWidth)
    {
        if (origWidth <= 0 || origHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(origWidth), "Image dimensions must be positive.");
        double scale = maxWidth > 0 ? Math.Min(1.0, (double)maxWidth / origWidth) : 1.0;
        return (Math.Max(1, (int)Math.Round(origWidth * scale)), Math.Max(1, (int)Math.Round(origHeight * scale)));
    }

    /// <summary>Downscales and JPEG-encodes a bitmap with high-quality bicubic sampling.</summary>
    public static byte[] EncodeJpeg(Bitmap source, int width, int height, long quality = JpegQuality)
    {
        using var resized = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        using (var graphics = Graphics.FromImage(resized))
        {
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            graphics.DrawImage(source, 0, 0, width, height);
        }

        using var stream = new MemoryStream();
        using var encoderParams = new EncoderParameters(1);
        encoderParams.Param[0] = new EncoderParameter(Encoder.Quality, quality);
        resized.Save(stream, JpegCodec, encoderParams);
        return stream.ToArray();
    }

    /// <summary>Maps view-space click coordinates back to the original image pixel space.</summary>
    public static (double X, double Y) ToOriginalCoords(double viewX, double viewY, int viewWidth, int viewHeight, int origWidth, int origHeight)
    {
        if (viewWidth <= 0 || viewHeight <= 0)
            return (viewX, viewY);
        return (viewX * origWidth / viewWidth, viewY * origHeight / viewHeight);
    }

    /// <summary>Checks inclusive containment in <c>[x1, y1, x2, y2]</c> and computes Euclidean distance to box center.</summary>
    public static (bool Hit, double DistanceToCenterPx) EvaluatePoint(double origX, double origY, int[] bbox)
    {
        if (bbox.Length != 4)
            return (false, double.NaN);

        int x1 = bbox[0], y1 = bbox[1], x2 = bbox[2], y2 = bbox[3];
        bool hit = origX >= x1 && origX <= x2 && origY >= y1 && origY <= y2;
        double cx = (x1 + x2) / 2.0;
        double cy = (y1 + y2) / 2.0;
        double dist = Math.Sqrt(Math.Pow(origX - cx, 2) + Math.Pow(origY - cy, 2));
        return (hit, Math.Round(dist, 1));
    }

    /// <summary>Runs one grounding sample against <paramref name="model"/> without touching the live desktop.</summary>
    public static async Task<BenchTaskResult> RunSampleAsync(
        IModel model,
        ScreenSpotSample sample,
        Bitmap original,
        GroundingOptions options,
        CancellationToken ct = default)
    {
        var clock = Stopwatch.StartNew();
        var (viewWidth, viewHeight) = ScaleViewSize(original.Width, original.Height, options.ViewWidth);
        var viewJpeg = EncodeJpeg(original, viewWidth, viewHeight);
        var captureBounds = new Rectangle(0, 0, original.Width, original.Height);
        string windowLabel = $"{sample.Application} ({sample.Platform})";

        double totalCost = 0;
        int turns = 0;
        bool usedCloseUp = false;
        byte[]? closeUpJpeg = null;
        Region? closeUpRegion = null;
        string history = "";

        int maxTurns = Math.Max(1, options.MaxTurns);
        try
        {
            while (turns < maxTurns)
            {
                turns++;
                bool isFinalTurn = turns >= maxTurns;
                bool needsCascadeCrop = options.Mode == GroundingMode.Cascade && !usedCloseUp && !isFinalTurn;
                string goal = BuildGoal(sample.Instruction, needsCascadeCrop, closeUpRegion is not null, isFinalTurn);
                var view = new ScreenView(viewJpeg, viewWidth, viewHeight, windowLabel, [], "", closeUpJpeg, closeUpRegion);

                var reply = await model.DecideAsync(goal, history, view, options.Effort, ct);
                totalCost += reply.Cost;
                var actions = reply.Value.Actions;

                if (actions.Count == 0)
                {
                    history += $"\nTurn {turns}: empty actions returned ({reply.Value.Observation}). Return a single `click` (or `closeup` if requested) with x, y coordinates.";
                    continue;
                }

                var closeUpAction = actions.FirstOrDefault(a => a.Op == "closeup");
                var clickAction = actions.FirstOrDefault(a => a.IsClick);

                if (needsCascadeCrop)
                {
                    var anchor = closeUpAction ?? clickAction ?? actions.FirstOrDefault(a => a.Op == "move") ?? actions.FirstOrDefault(a => TryExtractPoint(a) is not null);
                    if (anchor is not null)
                    {
                        Region? requested = anchor.Op == "closeup"
                            ? BuildCloseUpRegion(anchor, viewWidth, viewHeight)
                            : TryExtractPoint(anchor) is { } pt
                                ? new Region(Math.Clamp(pt.X, 0, Math.Max(0, viewWidth - 1)), Math.Clamp(pt.Y, 0, Math.Max(0, viewHeight - 1)), 0, 0)
                                : null;

                        if (requested is not null && CloseUp.Crop(original, captureBounds, requested, viewWidth, viewHeight) is { } crop)
                        {
                            (closeUpJpeg, closeUpRegion) = crop;
                            usedCloseUp = true;
                            double ptX = requested.Width > 0 ? requested.X + requested.Width / 2.0 : requested.X;
                            double ptY = requested.Height > 0 ? requested.Y + requested.Height / 2.0 : requested.Y;
                            history = $"Turn {turns}: zoomed in around ({ptX:F0}, {ptY:F0}). A ruler-annotated CLOSE-UP is attached—read exact full-screen x, y from its rulers and return a single click.";
                            continue;
                        }
                    }

                    if (clickAction is not null)
                        return ScoreClick(sample, clickAction, viewWidth, viewHeight, original.Width, original.Height, turns, usedCloseUp, totalCost, clock.Elapsed.TotalSeconds, "cascade fallback");

                    history += $"\nTurn {turns}: expected `closeup` with x, y, got {string.Join(", ", actions.Select(a => a.Op))}.";
                    continue;
                }

                if (clickAction is not null)
                    return ScoreClick(sample, clickAction, viewWidth, viewHeight, original.Width, original.Height, turns, usedCloseUp, totalCost, clock.Elapsed.TotalSeconds);

                if (!isFinalTurn && closeUpAction is not null)
                {
                    var requested = BuildCloseUpRegion(closeUpAction, viewWidth, viewHeight);
                    if (CloseUp.Crop(original, captureBounds, requested, viewWidth, viewHeight) is { } crop)
                    {
                        (closeUpJpeg, closeUpRegion) = crop;
                        usedCloseUp = true;
                        history = $"Turn {turns}: zoomed in around ({closeUpAction.X:F0}, {closeUpAction.Y:F0}). A ruler-annotated CLOSE-UP is attached—read exact full-screen x, y from its rulers and return a single click.";
                        continue;
                    }
                    history += $"\nTurn {turns}: close-up crop failed; click directly.";
                    continue;
                }

                if (isFinalTurn)
                {
                    var fallbackAction = closeUpAction ?? actions.FirstOrDefault(a => a.Op == "move") ?? actions.FirstOrDefault(a => TryExtractPoint(a) is not null);
                    if (fallbackAction is not null && TryExtractPoint(fallbackAction) is { } pt)
                        return ScorePoint(sample, pt.X, pt.Y, viewWidth, viewHeight, original.Width, original.Height, turns, usedCloseUp, totalCost, clock.Elapsed.TotalSeconds, "final-turn fallback");
                }

                history += $"\nTurn {turns}: expected a `click` with x, y, got {string.Join(", ", actions.Select(a => a.Op))}. Do NOT return keys, drawings, or empty actions.";
            }

            return new BenchTaskResult(
                sample.Id, sample.Application, sample.UiType, sample.Instruction,
                Passed: false, turns, usedCloseUp, totalCost, clock.Elapsed.TotalSeconds,
                Note: "No click produced within turn limit.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new BenchTaskResult(
                sample.Id, sample.Application, sample.UiType, sample.Instruction,
                Passed: false, turns, usedCloseUp, totalCost, clock.Elapsed.TotalSeconds,
                Note: $"Error: {ex.Message}");
        }
    }

    private static BenchTaskResult ScoreClick(
        ScreenSpotSample sample,
        AgentAction click,
        int viewWidth,
        int viewHeight,
        int origWidth,
        int origHeight,
        int turns,
        bool usedCloseUp,
        double cost,
        double seconds,
        string note = "") =>
        ScorePoint(sample, click.X, click.Y, viewWidth, viewHeight, origWidth, origHeight, turns, usedCloseUp, cost, seconds, note);

    private static BenchTaskResult ScorePoint(
        ScreenSpotSample sample,
        double viewX,
        double viewY,
        int viewWidth,
        int viewHeight,
        int origWidth,
        int origHeight,
        int turns,
        bool usedCloseUp,
        double cost,
        double seconds,
        string note = "")
    {
        var (origX, origY) = ToOriginalCoords(viewX, viewY, viewWidth, viewHeight, origWidth, origHeight);
        var (hit, dist) = EvaluatePoint(origX, origY, sample.Bbox);
        return new BenchTaskResult(
            sample.Id, sample.Application, sample.UiType, sample.Instruction,
            hit, turns, usedCloseUp, cost, seconds,
            Math.Round(origX, 1), Math.Round(origY, 1), dist, note);
    }

    private static (double X, double Y)? TryExtractPoint(AgentAction action)
    {
        if (action.Op is "box" or "circle" && action.X2 > 0 && action.Y2 > 0)
            return ((action.X + action.X2) / 2.0, (action.Y + action.Y2) / 2.0);
        if (action.Op == "arrow" && (action.X2 > 0 || action.Y2 > 0))
            return (action.X2, action.Y2);
        if (action.X > 0 || action.Y > 0)
        {
            if (action.X2 > action.X && action.Y2 > action.Y)
                return ((action.X + action.X2) / 2.0, (action.Y + action.Y2) / 2.0);
            return (action.X, action.Y);
        }
        return null;
    }

    private static Region BuildCloseUpRegion(AgentAction action, int viewWidth, int viewHeight)
    {
        double x = Math.Clamp(action.X, 0, Math.Max(0, viewWidth - 1));
        double y = Math.Clamp(action.Y, 0, Math.Max(0, viewHeight - 1));
        if (action.X2 > x && action.Y2 > y)
            return new Region(x, y, action.X2 - x, action.Y2 - y);

        return new Region(x, y, 0, 0);
    }

    private static string BuildGoal(string instruction, bool needsCascadeCrop, bool hasCloseUp, bool isFinalTurn)
    {
        if (needsCascadeCrop)
            return $"Operate the UI (step 1 of 2 — zoom first). You want to click the UI element for: \"{instruction}\". Return a single `closeup` action with x, y centered on that element in full-screen screenshot pixels. Do NOT draw boxes/arrows/bubbles, do NOT use keyboard shortcuts, and do NOT return empty actions.";

        if (hasCloseUp)
            return $"Operate the UI (final step). Click precisely on the UI element for: \"{instruction}\". Read the exact full-screen x and y coordinates from the top and left rulers on the attached CLOSE-UP image and return a single `click` action now. Do NOT call `closeup`, drawings, or keyboard shortcuts.";

        if (isFinalTurn)
            return $"Operate the UI (final turn). Click precisely on the UI element for: \"{instruction}\". You MUST return a single `click` action with screenshot pixel coordinates (x, y) now. Do NOT call `closeup`, drawings, keyboard shortcuts, or empty actions.";

        return $"Operate the UI. Click precisely on the UI element for: \"{instruction}\". Return a single `click` with screenshot pixel coordinates (x, y), or call `closeup` with (x, y) first if the icon or label is tiny, crowded, or hard to read. Do NOT use keyboard shortcuts, drawings, or empty actions.";
    }
}
