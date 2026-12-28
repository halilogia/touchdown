using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Touchdown.UI;

/// <summary>
/// Subtle bottom-left floating caption pill for live spoken text. Click-through, non-activating,
/// and excluded from screenshots so it never blocks input or appears to the model.
/// </summary>
internal sealed class SpeechCaption : Window
{
    internal enum CaptionKind { Live, Final, Error }

    private static readonly Brush PanelBrush = Frozen(0xEE, 0x15, 0x17, 0x1B);
    private static readonly Brush LineBrush = Frozen(0x33, 0xFF, 0xFF, 0xFF);
    private static readonly Brush InkBrush = Frozen(0xFF, 0xF3, 0xF1, 0xEC);
    private static readonly Brush AmberBrush = Frozen(0xFF, 0xF2, 0xB8, 0x4B);
    private static readonly Brush GreenBrush = Frozen(0xFF, 0x7C, 0xCB, 0x8B);
    private static readonly Brush CoralBrush = Frozen(0xFF, 0xFF, 0x9B, 0x87);

    private readonly Ellipse _dot;
    private readonly TextBlock _text;
    private readonly DispatcherTimer _hideTimer = new();
    private IntPtr _handle;
    private int _generation;

    internal string CurrentText => _text.Text;
    internal bool IsShown => IsVisible && _text.Text.Length > 0;

    public SpeechCaption()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        Opacity = 0;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");

        _dot = new Ellipse
        {
            Width = 8,
            Height = 8,
            Fill = AmberBrush,
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center
        };

        _text = new TextBlock
        {
            FontSize = 13,
            Foreground = InkBrush,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 370,
            VerticalAlignment = VerticalAlignment.Center
        };

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(_dot);
        row.Children.Add(_text);

        Content = new Border
        {
            Background = PanelBrush,
            BorderBrush = LineBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(12, 7, 12, 7),
            MaxWidth = 420,
            Margin = new Thickness(0, 0, 0, 0),
            Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 3, Opacity = 0.45 },
            Child = row
        };

        SourceInitialized += (_, _) =>
        {
            _handle = new WindowInteropHelper(this).Handle;
            Native.SetExtendedStyle(_handle, Native.ClickThrough | Native.NoActivate | Native.ToolWindow, true);
            Native.HideFromScreenshots(_handle);
        };

        _hideTimer.Tick += (_, _) =>
        {
            _hideTimer.Stop();
            FadeOut();
        };
    }

    public void ShowText(string text, IntPtr anchorHandle, CaptionKind kind = CaptionKind.Live, bool persist = false)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            HideNow();
            return;
        }

        _generation++;
        _hideTimer.Stop();

        _dot.Fill = kind switch
        {
            CaptionKind.Final => GreenBrush,
            CaptionKind.Error => CoralBrush,
            _ => AmberBrush
        };
        _dot.BeginAnimation(OpacityProperty, kind == CaptionKind.Live && SystemParameters.ClientAreaAnimation
            ? new DoubleAnimation(1, 0.35, TimeSpan.FromMilliseconds(650)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever }
            : null);
        if (kind != CaptionKind.Live || !SystemParameters.ClientAreaAnimation)
            _dot.Opacity = 1;

        _text.Text = text;
        if (!IsVisible) Show();
        UpdateLayout();
        Position(anchorHandle);

        BeginAnimation(OpacityProperty, null);
        if (SystemParameters.ClientAreaAnimation)
            BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(120)));
        else
            Opacity = 1;

        if (!persist)
        {
            _hideTimer.Interval = kind switch
            {
                CaptionKind.Final => TimeSpan.FromSeconds(2.8),
                CaptionKind.Error => TimeSpan.FromSeconds(4.5),
                _ => TimeSpan.FromSeconds(4.0)
            };
            _hideTimer.Start();
        }
    }

    public void HideNow()
    {
        _generation++;
        _hideTimer.Stop();
        _dot.BeginAnimation(OpacityProperty, null);
        BeginAnimation(OpacityProperty, null);
        _text.Text = "";
        Opacity = 0;
        if (IsVisible) Hide();
    }

    private void FadeOut()
    {
        int gen = _generation;
        if (!SystemParameters.ClientAreaAnimation)
        {
            HideNow();
            return;
        }
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(200));
        fade.Completed += (_, _) =>
        {
            if (_generation != gen) return;
            _dot.BeginAnimation(OpacityProperty, null);
            _text.Text = "";
            if (IsVisible) Hide();
        };
        BeginAnimation(OpacityProperty, fade);
    }

    private void Position(IntPtr anchorHandle)
    {
        var screen = anchorHandle != IntPtr.Zero
            ? System.Windows.Forms.Screen.FromHandle(anchorHandle)
            : System.Windows.Forms.Screen.PrimaryScreen!;
        var work = screen.WorkingArea;
        var dpi = VisualTreeHelper.GetDpi(this);
        double height = ActualHeight > 0 ? ActualHeight : DesiredSize.Height;
        Left = work.Left / dpi.DpiScaleX + 16;
        Top = work.Bottom / dpi.DpiScaleY - height - 16;

        var after = VisualTreeHelper.GetDpi(this);
        if (Math.Abs(after.DpiScaleX - dpi.DpiScaleX) > 0.01 || Math.Abs(after.DpiScaleY - dpi.DpiScaleY) > 0.01)
        {
            UpdateLayout();
            height = ActualHeight > 0 ? ActualHeight : DesiredSize.Height;
            Left = work.Left / after.DpiScaleX + 16;
            Top = work.Bottom / after.DpiScaleY - height - 16;
        }
    }

    private static Brush Frozen(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }
}
