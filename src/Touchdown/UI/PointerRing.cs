using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace Touchdown.UI;

/// <summary>Touchdown's own cursor and click ripple. Click-through and excluded from screenshots so only the user sees it.</summary>
internal sealed class PointerRing : Window
{
    private const double SizeDip = 72, TipOffset = 24;
    private static readonly Brush Amber = Frozen(0xFF, 0xF2, 0xB8, 0x4B);
    private static readonly Brush Outline = Frozen(0xFF, 0x18, 0x1A, 0x1F);

    private readonly Ellipse _ripple;
    private IntPtr _handle;

    public PointerRing()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        Width = Height = SizeDip;
        Left = Top = -32000;
        Opacity = 0;

        _ripple = new Ellipse
        {
            Width = 36, Height = 36, Stroke = Amber, StrokeThickness = 3.5, Opacity = 0,
            IsHitTestVisible = false
        };
        Canvas.SetLeft(_ripple, TipOffset - 18);
        Canvas.SetTop(_ripple, TipOffset - 18);

        var arrow = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M 24,24 L 24,45 L 29.5,39.5 L 33.5,48 L 36.8,46.4 L 32.8,38 L 40,38 Z"),
            Fill = Amber, Stroke = Outline, StrokeThickness = 1.8, StrokeLineJoin = PenLineJoin.Round,
            Effect = new DropShadowEffect { BlurRadius = 6, ShadowDepth = 1, Opacity = 0.55 },
            IsHitTestVisible = false
        };

        var canvas = new Canvas { Width = SizeDip, Height = SizeDip };
        canvas.Children.Add(_ripple);
        canvas.Children.Add(arrow);
        Content = canvas;

        SourceInitialized += (_, _) =>
        {
            _handle = new WindowInteropHelper(this).Handle;
            Native.SetExtendedStyle(_handle, Native.ClickThrough | Native.NoActivate | Native.ToolWindow, true);
            Native.HideFromScreenshots(_handle);
        };
    }

    public void MoveTo(int x, int y)
    {
        PlaceAt(x, y);
        BeginAnimation(OpacityProperty, null);
        Opacity = 1;
    }

    public void ShowAt(int x, int y)
    {
        MoveTo(x, y);
        _ripple.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(650)));
    }

    public void HideCursor()
    {
        _ripple.BeginAnimation(OpacityProperty, null);
        _ripple.Opacity = 0;
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(250)));
    }

    private void PlaceAt(int x, int y)
    {
        if (_handle == IntPtr.Zero) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        int offsetX = (int)Math.Round(TipOffset * dpi.DpiScaleX);
        int offsetY = (int)Math.Round(TipOffset * dpi.DpiScaleY);
        Native.SetWindowPos(_handle, -1, x - offsetX, y - offsetY, 0, 0, 0x1 | 0x10);
        var after = VisualTreeHelper.GetDpi(this);
        if (Math.Abs(after.DpiScaleX - dpi.DpiScaleX) > 0.01 || Math.Abs(after.DpiScaleY - dpi.DpiScaleY) > 0.01)
        {
            offsetX = (int)Math.Round(TipOffset * after.DpiScaleX);
            offsetY = (int)Math.Round(TipOffset * after.DpiScaleY);
            Native.SetWindowPos(_handle, -1, x - offsetX, y - offsetY, 0, 0, 0x1 | 0x10);
        }
    }

    private static Brush Frozen(byte a, byte r, byte g, byte b) { var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b)); brush.Freeze(); return brush; }
}
