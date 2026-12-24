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
/// Bubbles, arrows and frames over the main screen, to explain something to the user. It takes no clicks and
/// is left out of screenshots, so it never hides anything from the model.
/// </summary>
internal sealed class DrawingLayer : Window
{
    private const double BubbleWidth = 340, Gap = 34, Edge = 12;
    private static readonly Brush Amber = Frozen(0xFF, 0xF2, 0xB8, 0x4B), Paper = Frozen(0xF7, 0x18, 0x1A, 0x1F), Ink = Frozen(0xFF, 0xF3, 0xF1, 0xEC);

    private readonly Canvas _canvas = new();
    private readonly List<Rect> _taken = [], _arrows = [];
    private readonly DispatcherTimer _forget = new();
    private int _letters;
    private long _shownAt;
    private IntPtr _handle;

    public DrawingLayer()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        Content = _canvas;
        SourceInitialized += (_, _) =>
        {
            _handle = new WindowInteropHelper(this).Handle;
            Native.SetExtendedStyle(_handle, Native.ClickThrough | Native.NoActivate | Native.ToolWindow, true);
            Native.HideFromScreenshots(_handle);
        };
        _forget.Tick += (_, _) =>
        {
            // Nobody has touched the PC since it was shown, so perhaps nobody has seen it yet.
            if (Native.IdleTime() > Environment.TickCount64 - _shownAt) { _forget.Interval = TimeSpan.FromSeconds(4); return; }
            Clear();
        };
    }

    internal Canvas Drawings => _canvas;

    public void Clear()
    {
        _forget.Stop();
        _canvas.Children.Clear();
        _taken.Clear();
        _arrows.Clear();
        _letters = 0;
        if (IsVisible) Hide();
    }

    /// <summary>Points are physical pixels of the main screen.</summary>
    public void Draw(Drawing drawing)
    {
        if (!IsVisible) Show();
        var screen = System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
        Native.SetWindowPos(_handle, -1, screen.X, screen.Y, screen.Width, screen.Height, 0x10);
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        Add(drawing with { X = drawing.X / scale, Y = drawing.Y / scale, X2 = drawing.X2 / scale, Y2 = drawing.Y2 / scale },
            new Size(screen.Width / scale, screen.Height / scale));
        _letters += drawing.Text.Length;
        _shownAt = Environment.TickCount64;
        _forget.Stop();
        _forget.Interval = ReadingTime(_letters);
        _forget.Start();
    }

    /// <summary>Long enough to notice and read everything that is shown, then it goes away by itself.</summary>
    internal static TimeSpan ReadingTime(int letters) => TimeSpan.FromSeconds(Math.Clamp(6 + letters / 12.0, 8, 30));

    internal void Add(Drawing d, Size screen)
    {
        switch (d.Kind)
        {
            case "bubble": Bubble(d, screen); break;
            case "arrow": Arrow(d, screen); break;
            case "box": Box(d, screen); break;
        }
    }

    private void Bubble(Drawing d, Size screen)
    {
        var body = Words(d.Text);
        body.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var target = new Point(d.X, d.Y);
        var place = PlaceBubble(target, body.DesiredSize, screen, _taken, _arrows);
        // The tail starts under the bubble, so its base is hidden.
        var root = new Point(Math.Clamp(target.X, place.Left + 24, Math.Max(place.Left + 24, place.Right - 24)), Math.Clamp(target.Y, place.Top + 16, Math.Max(place.Top + 16, place.Bottom - 16)));
        var side = target - root;
        if (side.Length > 1)
        {
            side.Normalize();
            var across = new Vector(-side.Y, side.X) * 9;
            Show(new Polygon { Points = [root + across, target, root - across], Fill = Amber });
        }
        Canvas.SetLeft(body, place.Left);
        Canvas.SetTop(body, place.Top);
        Show(body);
        _taken.Add(place);
    }

    /// <summary>Beside the point it explains, inside the screen and, if there is room, not over another text or an arrow.</summary>
    internal static Rect PlaceBubble(Point target, Size size, Size screen, IReadOnlyList<Rect> taken, IReadOnlyList<Rect>? arrows = null)
    {
        double x = target.X - size.Width / 2, y = target.Y - size.Height / 2;
        Rect[] choices =
        [
            new(new Point(x, target.Y - Gap - size.Height), size), new(new Point(x, target.Y + Gap), size),
            new(new Point(target.X + Gap, y), size), new(new Point(target.X - Gap - size.Width, y), size)
        ];
        var inside = choices.Select(c => Inside(c, screen)).Where(c => !c.Contains(target)).ToList();
        var free = inside.Where(c => !taken.Any(c.IntersectsWith)).ToList();
        return free.Where(c => arrows is null || !arrows.Any(c.IntersectsWith)).Concat(free).Concat(inside).Append(Inside(choices[0], screen)).First();
    }

    private static Rect Inside(Rect r, Size screen) => new(
        Math.Max(Edge, Math.Min(r.X, screen.Width - r.Width - Edge)), Math.Max(Edge, Math.Min(r.Y, screen.Height - r.Height - Edge)), r.Width, r.Height);

    private void Arrow(Drawing d, Size screen)
    {
        Point from = new(d.X, d.Y), to = new(d.X2, d.Y2);
        var along = to - from;
        if (along.Length < 8) return;
        along.Normalize();
        var across = new Vector(-along.Y, along.X);
        var neck = to - along * 20;
        Show(new Line { X1 = from.X, Y1 = from.Y, X2 = neck.X, Y2 = neck.Y, Stroke = Amber, StrokeThickness = 5, StrokeStartLineCap = PenLineCap.Round, Effect = Shadow() });
        Show(new Polygon { Points = [to, neck + across * 12, neck - across * 12], Fill = Amber });
        // Small pieces along the line, because one rectangle around a slanted arrow would block far too much.
        for (double at = 0, length = (to - from).Length; at <= length; at += 16)
            _arrows.Add(new Rect(from + along * at - new Vector(8, 8), new Size(16, 16)));
        if (d.Text.Length == 0) return;
        var words = Words(d.Text);
        words.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        // The words sit behind the arrow's tail.
        Put(words, new Point(from.X - words.DesiredSize.Width / 2 - along.X * (words.DesiredSize.Width / 2 + 10), from.Y - words.DesiredSize.Height / 2 - along.Y * (words.DesiredSize.Height / 2 + 10)), screen);
    }

    private void Box(Drawing d, Size screen)
    {
        var frame = new Rect(new Point(d.X, d.Y), new Point(d.X2, d.Y2));
        var shape = new Rectangle { Width = Math.Max(8, frame.Width), Height = Math.Max(8, frame.Height), RadiusX = 8, RadiusY = 8, Stroke = Amber, StrokeThickness = 4, Effect = Shadow() };
        Canvas.SetLeft(shape, frame.X);
        Canvas.SetTop(shape, frame.Y);
        Show(shape);
        if (d.Text.Length == 0) return;
        var words = Words(d.Text);
        words.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double above = frame.Y - words.DesiredSize.Height - 6;
        Put(words, new Point(frame.X, above >= Edge ? above : frame.Bottom + 6), screen);
    }

    private void Put(FrameworkElement words, Point at, Size screen)
    {
        words.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var place = Free(Inside(new Rect(at, words.DesiredSize), screen), screen, _taken);
        Canvas.SetLeft(words, place.X);
        Canvas.SetTop(words, place.Y);
        Show(words);
        _taken.Add(place);
    }

    /// <summary>Moves a text down, or up at the bottom of the screen, until it covers no other text.</summary>
    internal static Rect Free(Rect wanted, Size screen, IReadOnlyList<Rect> taken)
    {
        foreach (int way in new[] { 1, -1 })
        {
            var place = wanted;
            for (int tries = 0; tries <= taken.Count; tries++)
            {
                var hit = taken.FirstOrDefault(t => t.IntersectsWith(place), Rect.Empty);
                if (hit.IsEmpty) return place;
                place.Y = way > 0 ? hit.Bottom + 6 : hit.Top - place.Height - 6;
                if (place.Top < Edge || place.Bottom > screen.Height - Edge) break;
            }
        }
        return wanted;
    }

    private void Show(UIElement part)
    {
        part.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
        _canvas.Children.Add(part);
    }

    /// <summary>Every text looks the same: a dark bubble, because the page behind it may be any colour.</summary>
    private static Border Words(string text) => new()
    {
        Background = Paper, BorderBrush = Amber, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(14), Padding = new Thickness(14, 9, 14, 10), Effect = Shadow(),
        Child = new TextBlock { Text = text, FontSize = 16, Foreground = Ink, MaxWidth = BubbleWidth, TextWrapping = TextWrapping.Wrap }
    };

    private static DropShadowEffect Shadow() => new() { BlurRadius = 8, ShadowDepth = 1, Opacity = 0.6 };
    private static Brush Frozen(byte a, byte r, byte g, byte b) { var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b)); brush.Freeze(); return brush; }
}
