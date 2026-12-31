using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;

namespace Touchdown;

/// <summary>Produces a zoomed, clamped JPEG crop of a requested view region with full-screen coordinate rulers so the model can inspect fine details accurately.</summary>
public static class CloseUp
{
    internal const int RulerLeftPx = 36;
    internal const int RulerTopPx = 22;

    private const double MarginFraction = 0.10;
    private const double MinMarginPx = 20.0;
    private const double MinWidthPx = 240.0;
    private const double MinHeightPx = 135.0;
    private const double DefaultWidthPx = 640.0;
    private const double DefaultHeightPx = 360.0;
    private const double UpscaleFactor = 2.0;
    private const double MaxOutputWidthPx = 1280.0;
    private const long JpegQuality = 88L;

    private static readonly double[] TickCandidates = [10, 20, 25, 50, 100, 200, 250, 500];

    private static readonly ImageCodecInfo JpegCodec =
        ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);

    /// <summary>Chooses the smallest clean ruler tick spacing producing at most 8 intervals across <paramref name="span"/>.</summary>
    internal static double ChooseTickStep(double span)
    {
        if (span <= 0) return 50.0;
        foreach (double candidate in TickCandidates)
        {
            if (span / candidate <= 8.0)
                return candidate;
        }
        return 500.0;
    }

    /// <summary>Computes an expanded, clamped crop rectangle in capture coordinates for a region expressed in view coordinates.</summary>
    public static Rectangle ComputeCropRect(Region requested, Size captureSize, int viewWidth, int viewHeight)
    {
        if (captureSize.Width <= 0 || captureSize.Height <= 0)
            return Rectangle.Empty;

        double scaleX = viewWidth > 0 ? (double)captureSize.Width / viewWidth : 1.0;
        double scaleY = viewHeight > 0 ? (double)captureSize.Height / viewHeight : 1.0;

        double x, y, width, height;
        double atX = requested.X * scaleX;
        double atY = requested.Y * scaleY;

        if (requested.Width > 0 && requested.Height > 0)
        {
            double w = requested.Width * scaleX;
            double h = requested.Height * scaleY;
            bool fitsTopLeft = Holds(captureSize, atX, atY, w, h);
            bool fitsCentered = Holds(captureSize, atX - w / 2.0, atY - h / 2.0, w, h);
            if (!fitsTopLeft && fitsCentered)
            {
                x = atX - w / 2.0;
                y = atY - h / 2.0;
            }
            else
            {
                x = atX;
                y = atY;
            }
            width = w;
            height = h;
        }
        else
        {
            width = DefaultWidthPx;
            height = DefaultHeightPx;
            x = atX - width / 2.0;
            y = atY - height / 2.0;
        }

        double marginX = Math.Max(MinMarginPx, width * MarginFraction);
        double marginY = Math.Max(MinMarginPx, height * MarginFraction);
        x -= marginX;
        y -= marginY;
        width += 2.0 * marginX;
        height += 2.0 * marginY;

        if (width < MinWidthPx)
        {
            double centerX = x + width / 2.0;
            width = MinWidthPx;
            x = centerX - width / 2.0;
        }
        if (height < MinHeightPx)
        {
            double centerY = y + height / 2.0;
            height = MinHeightPx;
            y = centerY - height / 2.0;
        }

        double clampedW = Math.Min(width, captureSize.Width);
        double clampedH = Math.Min(height, captureSize.Height);
        double clampedX = Math.Clamp(x, 0.0, captureSize.Width - clampedW);
        double clampedY = Math.Clamp(y, 0.0, captureSize.Height - clampedH);

        int rectX = (int)Math.Round(clampedX);
        int rectY = (int)Math.Round(clampedY);
        int rectW = Math.Max(1, (int)Math.Round(clampedW));
        int rectH = Math.Max(1, (int)Math.Round(clampedH));

        if (rectX + rectW > captureSize.Width) rectX = Math.Max(0, captureSize.Width - rectW);
        if (rectY + rectH > captureSize.Height) rectY = Math.Max(0, captureSize.Height - rectH);
        rectW = Math.Min(rectW, captureSize.Width - rectX);
        rectH = Math.Min(rectH, captureSize.Height - rectY);

        return new Rectangle(rectX, rectY, rectW, rectH);
    }

    /// <summary>Crops, 2x upscales (total max width 1280 px including external rulers), annotates full-screen x/y rulers, and JPEG-encodes the requested view region.</summary>
    public static (byte[] Jpeg, Region Region)? Crop(Bitmap full, Rectangle captureBounds, Region requestedInView, int viewWidth, int viewHeight)
    {
        if (full.Width <= 0 || full.Height <= 0 || captureBounds.Width <= 0 || captureBounds.Height <= 0)
            return null;

        var crop = ComputeCropRect(requestedInView, full.Size, viewWidth, viewHeight);
        if (crop.IsEmpty || crop.Width <= 0 || crop.Height <= 0)
            return null;

        double maxContentWidth = MaxOutputWidthPx - RulerLeftPx;
        double outputScale = UpscaleFactor;
        if (crop.Width * outputScale > maxContentWidth)
            outputScale = maxContentWidth / crop.Width;

        int contentWidth = Math.Max(1, (int)Math.Round(crop.Width * outputScale));
        int contentHeight = Math.Max(1, (int)Math.Round(crop.Height * outputScale));
        int totalWidth = RulerLeftPx + contentWidth;
        int totalHeight = RulerTopPx + contentHeight;

        double toViewX = viewWidth > 0 ? (double)viewWidth / full.Width : 1.0;
        double toViewY = viewHeight > 0 ? (double)viewHeight / full.Height : 1.0;
        var exactViewRegion = new Region(crop.X * toViewX, crop.Y * toViewY, crop.Width * toViewX, crop.Height * toViewY);

        using var target = new Bitmap(totalWidth, totalHeight, PixelFormat.Format24bppRgb);
        using (var graphics = Graphics.FromImage(target))
        {
            graphics.Clear(Color.FromArgb(22, 24, 31));
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.SmoothingMode = SmoothingMode.HighQuality;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            graphics.CompositingQuality = CompositingQuality.HighQuality;
            graphics.DrawImage(full, new Rectangle(RulerLeftPx, RulerTopPx, contentWidth, contentHeight), crop, GraphicsUnit.Pixel);
            DrawCoordinateRuler(graphics, exactViewRegion, contentWidth, contentHeight);
        }

        using var parameters = new EncoderParameters(1);
        parameters.Param[0] = new EncoderParameter(Encoder.Quality, JpegQuality);
        using var stream = new MemoryStream();
        target.Save(stream, JpegCodec, parameters);

        return (stream.ToArray(), exactViewRegion);
    }

    private static void DrawCoordinateRuler(Graphics graphics, Region exactViewRegion, int contentWidth, int contentHeight)
    {
        int totalWidth = RulerLeftPx + contentWidth;
        int totalHeight = RulerTopPx + contentHeight;

        using var separatorPen = new Pen(Color.FromArgb(70, 78, 96), 1f);
        graphics.DrawLine(separatorPen, RulerLeftPx - 1, 0, RulerLeftPx - 1, totalHeight - 1);
        graphics.DrawLine(separatorPen, 0, RulerTopPx - 1, totalWidth - 1, RulerTopPx - 1);

        graphics.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        using var cornerBrush = new SolidBrush(Color.FromArgb(165, 175, 192));
        using var cornerFont = CreateRulerFont(7.0f, FontStyle.Regular);
        using var cornerFormat = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        graphics.DrawString("x,y", cornerFont, cornerBrush, new RectangleF(0, 0, RulerLeftPx - 1, RulerTopPx - 1), cornerFormat);

        if (exactViewRegion.Width <= 0 || exactViewRegion.Height <= 0)
            return;

        using var labelFont = CreateRulerFont(8.5f, FontStyle.Bold);
        using var labelBrush = new SolidBrush(Color.White);
        using var tickPen = new Pen(Color.White, 1f);
        using var darkGridPen = new Pen(Color.FromArgb(42, 0, 0, 0), 1f) { DashPattern = [3f, 4f] };
        using var lightGridPen = new Pen(Color.FromArgb(58, 0, 225, 255), 1f) { DashPattern = [3f, 4f], DashOffset = 1.5f };

        double stepX = ChooseTickStep(exactViewRegion.Width);
        double firstX = Math.Ceiling(exactViewRegion.X / stepX) * stepX;
        float lastLabelRight = float.NegativeInfinity;
        for (double tx = firstX; tx <= exactViewRegion.X + exactViewRegion.Width + 1e-6; tx += stepX)
        {
            float px = RulerLeftPx + (float)((tx - exactViewRegion.X) / exactViewRegion.Width * contentWidth);
            graphics.DrawLine(darkGridPen, px, RulerTopPx, px, totalHeight - 1);
            graphics.DrawLine(lightGridPen, px, RulerTopPx, px, totalHeight - 1);
            graphics.DrawLine(tickPen, px, RulerTopPx - 5, px, RulerTopPx - 1);

            string label = $"{tx:0}";
            SizeF sz = graphics.MeasureString(label, labelFont);
            float lx = Math.Clamp(px - sz.Width / 2f, RulerLeftPx + 2f, Math.Max(RulerLeftPx + 2f, totalWidth - sz.Width - 2f));
            if (lx >= lastLabelRight + 3f)
            {
                float ly = Math.Max(1f, (RulerTopPx - 4f - sz.Height) / 2f);
                graphics.DrawString(label, labelFont, labelBrush, lx, ly);
                lastLabelRight = lx + sz.Width;
            }
        }

        double stepY = ChooseTickStep(exactViewRegion.Height);
        double firstY = Math.Ceiling(exactViewRegion.Y / stepY) * stepY;
        float lastLabelBottom = float.NegativeInfinity;
        for (double ty = firstY; ty <= exactViewRegion.Y + exactViewRegion.Height + 1e-6; ty += stepY)
        {
            float py = RulerTopPx + (float)((ty - exactViewRegion.Y) / exactViewRegion.Height * contentHeight);
            graphics.DrawLine(darkGridPen, RulerLeftPx, py, totalWidth - 1, py);
            graphics.DrawLine(lightGridPen, RulerLeftPx, py, totalWidth - 1, py);
            graphics.DrawLine(tickPen, RulerLeftPx - 5, py, RulerLeftPx - 1, py);

            string label = $"{ty:0}";
            SizeF sz = graphics.MeasureString(label, labelFont);
            float ly = Math.Clamp(py - sz.Height / 2f, RulerTopPx + 1f, Math.Max(RulerTopPx + 1f, totalHeight - sz.Height - 1f));
            if (ly >= lastLabelBottom + 2f)
            {
                float lx = Math.Max(1f, RulerLeftPx - 7f - sz.Width);
                graphics.DrawString(label, labelFont, labelBrush, lx, ly);
                lastLabelBottom = ly + sz.Height;
            }
        }
    }

    private static Font CreateRulerFont(float sizePt, FontStyle style)
    {
        try
        {
            return new Font("Consolas", sizePt, style, GraphicsUnit.Point);
        }
        catch (ArgumentException)
        {
            return new Font("Segoe UI", sizePt, style, GraphicsUnit.Point);
        }
    }

    private static bool Holds(Size bounds, double x, double y, double width, double height) =>
        x >= -2.0 && y >= -2.0 && x + width <= bounds.Width + 2.0 && y + height <= bounds.Height + 2.0;
}
