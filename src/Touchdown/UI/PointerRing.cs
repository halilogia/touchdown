using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Touchdown.UI;

/// <summary>A short ring where the agent is about to click. It takes no clicks and is left out of screenshots.</summary>
internal sealed class PointerRing : Window
{
    private const int Pixels = 64;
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
        Width = Height = Pixels;
        Left = Top = -1000;
        Opacity = 0;
        Content = new Ellipse { Stroke = new SolidColorBrush(Color.FromRgb(0xF2, 0xB8, 0x4B)), StrokeThickness = 4, Margin = new Thickness(6) };
        SourceInitialized += (_, _) =>
        {
            _handle = new WindowInteropHelper(this).Handle;
            Native.SetExtendedStyle(_handle, Native.ClickThrough | Native.NoActivate | Native.ToolWindow, true);
            Native.HideFromScreenshots(_handle);
        };
    }

    public void ShowAt(int x, int y)
    {
        // Physical pixels, on top, without size change or activation.
        Native.GetWindowRect(_handle, out var r);
        Native.SetWindowPos(_handle, -1, x - (r.Right - r.Left) / 2, y - (r.Bottom - r.Top) / 2, 0, 0, 0x1 | 0x10);
        BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(900)));
    }
}
