using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace Touchdown;

/// <summary>Produces a zoomed, clamped JPEG crop of a requested view region so the model can inspect fine details.</summary>
public static class CloseUp
{
    private const double MarginFraction = 0.10;
    private const double MinMarginPx = 20.0;
    private const double MinWidthPx = 240.0;
    private const double MinHeightPx = 135.0;
    private const double DefaultWidthPx = 640.0;
    private const double DefaultHeightPx = 360.0;
    private const double UpscaleFactor = 2.0;
    private const double MaxOutputWidthPx = 1280.0;
    private const long JpegQuality = 88L;

    private static readonly ImageCodecInfo JpegCodec =
        ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);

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

    /// <summary>Crops, 2x upscales (max width 1280 px), and JPEG-encodes the requested view region, returning the exact region in view coordinates.</summary>
    public static (byte[] Jpeg, Region Region)? Crop(Bitmap full, Rectangle captureBounds, Region requestedInView, int viewWidth, int viewHeight)
    {
        if (full.Width <= 0 || full.Height <= 0 || captureBounds.Width <= 0 || captureBounds.Height <= 0)
            return null;

        var crop = ComputeCropRect(requestedInView, full.Size, viewWidth, viewHeight);
        if (crop.IsEmpty || crop.Width <= 0 || crop.Height <= 0)
            return null;

        double outputScale = UpscaleFactor;
        if (crop.Width * outputScale > MaxOutputWidthPx)
            outputScale = MaxOutputWidthPx / crop.Width;

        int outWidth = Math.Max(1, (int)Math.Round(crop.Width * outputScale));
        int outHeight = Math.Max(1, (int)Math.Round(crop.Height * outputScale));

        using var target = new Bitmap(outWidth, outHeight, PixelFormat.Format24bppRgb);
        using (var graphics = Graphics.FromImage(target))
        {
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.SmoothingMode = SmoothingMode.HighQuality;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            graphics.CompositingQuality = CompositingQuality.HighQuality;
            graphics.DrawImage(full, new Rectangle(0, 0, outWidth, outHeight), crop, GraphicsUnit.Pixel);
        }

        using var parameters = new EncoderParameters(1);
        parameters.Param[0] = new EncoderParameter(Encoder.Quality, JpegQuality);
        using var stream = new MemoryStream();
        target.Save(stream, JpegCodec, parameters);

        double toViewX = viewWidth > 0 ? (double)viewWidth / full.Width : 1.0;
        double toViewY = viewHeight > 0 ? (double)viewHeight / full.Height : 1.0;
        var exactViewRegion = new Region(crop.X * toViewX, crop.Y * toViewY, crop.Width * toViewX, crop.Height * toViewY);

        return (stream.ToArray(), exactViewRegion);
    }

    private static bool Holds(Size bounds, double x, double y, double width, double height) =>
        x >= -2.0 && y >= -2.0 && x + width <= bounds.Width + 2.0 && y + height <= bounds.Height + 2.0;
}
