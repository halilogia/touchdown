using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace Touchdown.Bench;

/// <summary>Evaluates Touchdown's visual grounding accuracy on static high-resolution screenshots.</summary>
public static class GroundingRunner
{
    private const long JpegQuality = 85L;
    private const int DefaultCascadeBoxHalf = 140;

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
                bool isCascadeTurn1 = options.Mode == GroundingMode.Cascade && turns == 1;
                string goal = BuildGoal(sample.Instruction, options.Mode, turns, closeUpRegion is not null);
                var view = new ScreenView(viewJpeg, viewWidth, viewHeight, windowLabel, [], "", closeUpJpeg, closeUpRegion);
                string effort = isCascadeTurn1 ? options.Effort : (closeUpRegion is not null ? options.Effort : options.Effort);

                var reply = await model.DecideAsync(goal, history, view, effort, ct);
                totalCost += reply.Cost;
                var actions = reply.Value.Actions;

                if (actions.Count == 0)
                {
                    history += $"\nTurn {turns}: no action returned ({reply.Value.Observation}).";
                    continue;
                }

                var closeUpAction = actions.FirstOrDefault(a => a.Op == "closeup");
                var clickAction = actions.FirstOrDefault(a => a.IsClick);

                if (isCascadeTurn1)
                {
                    var anchor = closeUpAction ?? clickAction ?? actions.FirstOrDefault(a => a.Op == "move");
                    if (anchor is not null)
                    {
                        var requested = BuildCloseUpRegion(anchor, viewWidth, viewHeight);
                        if (CloseUp.Crop(original, captureBounds, requested, viewWidth, viewHeight) is { } crop)
                        {
                            (closeUpJpeg, closeUpRegion) = crop;
                            usedCloseUp = true;
                            history = $"Turn 1 located approximate area around ({anchor.X:F0}, {anchor.Y:F0}). A zoomed 2x close-up is now attached.";
                            continue;
                        }
                    }

                    if (clickAction is not null)
                        return ScoreClick(sample, clickAction, viewWidth, viewHeight, original.Width, original.Height, turns, usedCloseUp, totalCost, clock.Elapsed.TotalSeconds, "cascade fallback");

                    history += $"\nTurn {turns}: no usable coordinates returned.";
                    continue;
                }

                if (clickAction is not null)
                    return ScoreClick(sample, clickAction, viewWidth, viewHeight, original.Width, original.Height, turns, usedCloseUp, totalCost, clock.Elapsed.TotalSeconds);

                if (closeUpAction is not null)
                {
                    var requested = BuildCloseUpRegion(closeUpAction, viewWidth, viewHeight);
                    if (CloseUp.Crop(original, captureBounds, requested, viewWidth, viewHeight) is { } crop)
                    {
                        (closeUpJpeg, closeUpRegion) = crop;
                        usedCloseUp = true;
                        history = $"Turn {turns}: requested close-up around ({closeUpAction.X:F0}, {closeUpAction.Y:F0}). Use it to click accurately.";
                        continue;
                    }
                    history += $"\nTurn {turns}: close-up crop failed; click directly.";
                    continue;
                }

                history += $"\nTurn {turns}: expected click or closeup, got {string.Join(", ", actions.Select(a => a.Op))}.";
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
        string note = "")
    {
        var (origX, origY) = ToOriginalCoords(click.X, click.Y, viewWidth, viewHeight, origWidth, origHeight);
        var (hit, dist) = EvaluatePoint(origX, origY, sample.Bbox);
        return new BenchTaskResult(
            sample.Id, sample.Application, sample.UiType, sample.Instruction,
            hit, turns, usedCloseUp, cost, seconds,
            Math.Round(origX, 1), Math.Round(origY, 1), dist, note);
    }

    private static Region BuildCloseUpRegion(AgentAction action, int viewWidth, int viewHeight)
    {
        double x = Math.Clamp(action.X, 0, Math.Max(0, viewWidth - 1));
        double y = Math.Clamp(action.Y, 0, Math.Max(0, viewHeight - 1));
        if (action.X2 > x && action.Y2 > y)
            return new Region(x, y, action.X2 - x, action.Y2 - y);

        return new Region(
            Math.Max(0, x - DefaultCascadeBoxHalf),
            Math.Max(0, y - DefaultCascadeBoxHalf),
            DefaultCascadeBoxHalf * 2,
            DefaultCascadeBoxHalf * 2);
    }

    private static string BuildGoal(string instruction, GroundingMode mode, int turn, bool hasCloseUp)
    {
        if (mode == GroundingMode.Cascade && turn == 1)
            return $"GUI grounding benchmark (step 1 of 2, coarse localization). Locate the UI element for: \"{instruction}\". Call `closeup` centered on the target area (or with x,y,x2,y2 bounding it) so you can verify it at 2x zoom next turn. Do not guess a final click yet.";

        if (hasCloseUp)
            return $"GUI grounding benchmark (final step). Click precisely on the UI element for: \"{instruction}\". A zoomed 2x close-up is attached for verification; return a single `click` using global screenshot pixel coordinates (x, y) inside the target element.";

        return $"GUI grounding benchmark. Click precisely on the UI element for: \"{instruction}\". Return a single `click` with global screenshot pixel coordinates (x, y), or call `closeup` first if the icon or text is too small to read reliably.";
    }
}
