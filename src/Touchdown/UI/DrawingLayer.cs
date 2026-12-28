using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Touchdown.UI;

/// <summary>
/// Bubbles, arrows and frames over the main screen, to explain something to the user. It is left out of screenshots,
/// so it never hides anything from the model. Only the user can touch it, and only the texts: they can be moved and closed.
/// </summary>
internal sealed class DrawingLayer : Window
{
    private const double BubbleWidth = 340, LongWidth = 560, Gap = 34, Edge = 12;
    private static readonly Brush Amber = Frozen(0xFF, 0xF2, 0xB8, 0x4B), Paper = Frozen(0xF7, 0x18, 0x1A, 0x1F), Ink = Frozen(0xFF, 0xF3, 0xF1, 0xEC);

    private static readonly Dictionary<string, Brush> Colors = new()
    {
        ["red"] = Frozen(0xFF, 0xF2, 0x5C, 0x4B), ["green"] = Frozen(0xFF, 0x6F, 0xCF, 0x7F), ["blue"] = Frozen(0xFF, 0x5B, 0xA8, 0xF5), ["white"] = Frozen(0xFF, 0xF3, 0xF1, 0xEC)
    };

    private readonly Canvas _canvas = new();
    private readonly List<Note> _notes = [];
    private readonly List<Rect> _arrows = [];
    private readonly DispatcherTimer _hand = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private readonly object _touch = new();
    private int _aside;
    private readonly DispatcherTimer _forget = new();
    private int _letters;
    private long _shownAt;
    private IntPtr _handle;
    private Note? _streamNote;
    private TextBlock? _streamWords;
    private bool _streamClosedByUser;

    public bool HasStream => _streamNote is not null;
    public void BeginTurn() => _streamClosedByUser = false;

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
            if (IsPointed) { _forget.Interval = TimeSpan.FromSeconds(4); return; }
            // Nobody has touched the PC since it was shown, so perhaps nobody has seen it yet.
            if (Native.IdleTime() > Environment.TickCount64 - _shownAt) { _forget.Interval = TimeSpan.FromSeconds(4); return; }
            Clear();
        };
        // Clicks go through everything except a text that is under the user's mouse.
        _hand.Tick += (_, _) =>
        {
            bool pointed = IsPointed;
            lock (_touch) Native.SetExtendedStyle(_handle, Native.ClickThrough, _aside > 0 || !pointed);
        };
    }

    /// <summary>A text on the screen with what belongs to it: the tail of a bubble, or the arrow or frame it names.</summary>
    internal sealed class Note(Border body, Point? target, params UIElement[] parts)
    {
        public Border Body => body;
        public Point? Target => target;
        public UIElement[] Parts => parts;
        public Rect Place;
        public bool Moved;
    }

    internal IReadOnlyList<Note> Notes => _notes;

    private List<Rect> Taken => [.. _notes.Select(n => n.Place)];

    private System.Drawing.Rectangle _screen = System.Windows.Forms.Screen.PrimaryScreen!.Bounds;

    /// <summary>The user's mouse is on a text or moves one.</summary>
    public bool IsPointed
    {
        get
        {
            if (_notes.Count == 0 || !IsVisible) return false;
            if (_notes.Any(n => n.Body.IsMouseCaptured)) return true;
            if (!Native.GetCursorPos(out var at)) return false;
            var dpi = VisualTreeHelper.GetDpi(this);
            return _notes.Any(n => n.Place.Contains((at.X - _screen.X) / dpi.DpiScaleX, (at.Y - _screen.Y) / dpi.DpiScaleY));
        }
    }

    private (System.Drawing.Rectangle Screen, double ScaleX, double ScaleY) PrepareFor(double physX, double physY)
    {
        _screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)Math.Round(physX), (int)Math.Round(physY))).Bounds;
        if (!IsVisible) Show();
        Native.SetWindowPos(_handle, -1, _screen.X, _screen.Y, _screen.Width, _screen.Height, 0x10);
        var dpi = VisualTreeHelper.GetDpi(this);
        return (_screen, dpi.DpiScaleX, dpi.DpiScaleY);
    }

    /// <summary>The program itself is about to click, so nothing may be in the way. Can be called from any thread.</summary>
    public void StepAside(bool aside)
    {
        lock (_touch)
        {
            _aside += aside ? 1 : -1;
            if (aside && _handle != IntPtr.Zero) Native.SetExtendedStyle(_handle, Native.ClickThrough, true);
        }
    }

    internal void MoveTo(Note note, Point place)
    {
        note.Moved = true;
        note.Place = new Rect(place, note.Place.Size);
        Canvas.SetLeft(note.Body, place.X);
        Canvas.SetTop(note.Body, place.Y);
        if (note.Target is { } target) ((Polygon)note.Parts[0]).Points = Tail(note.Place, target);
        // Whoever moves a text wants to keep it; it goes with the cross, Esc or the next drawings.
        _forget.Stop();
    }

    internal void Close(Note note)
    {
        if (note == _streamNote) { _streamNote = null; _streamWords = null; _streamClosedByUser = true; }
        _notes.Remove(note);
        _canvas.Children.Remove(note.Body);
        foreach (var part in note.Parts) _canvas.Children.Remove(part);
        if (_canvas.Children.Count == 0) Clear();
    }

    private void AddNote(Border body, Rect place, Point? target, params UIElement[] parts)
    {
        var note = new Note(body, target, parts) { Place = place };
        Canvas.SetLeft(body, place.X);
        Canvas.SetTop(body, place.Y);
        Vector grip = default;
        body.MouseLeftButtonDown += (_, e) => { grip = e.GetPosition(_canvas) - note.Place.TopLeft; body.CaptureMouse(); };
        body.MouseMove += (_, e) => { if (body.IsMouseCaptured) MoveTo(note, Inside(new Rect(e.GetPosition(_canvas) - grip, note.Place.Size), _canvas.RenderSize).TopLeft); };
        body.MouseLeftButtonUp += (_, _) => body.ReleaseMouseCapture();
        ((DockPanel)body.Child).Children[0].MouseLeftButtonDown += (_, e) => { e.Handled = true; Close(note); };
        Show(body);
        _notes.Add(note);
    }

    internal Canvas Drawings => _canvas;

    public void Clear()
    {
        _forget.Stop();
        _hand.Stop();
        _canvas.Children.Clear();
        _notes.Clear();
        _arrows.Clear();
        _streamNote = null;
        _streamWords = null;
        _letters = 0;
        if (IsVisible) Hide();
    }

    /// <summary>Updates a live answer bubble in place as tokens arrive, without flickering or starting the auto-hide timer early.</summary>
    public void Stream(string text, double anchorX, double anchorY)
    {
        if (string.IsNullOrEmpty(text) || _streamClosedByUser) return;
        if (_streamNote is null) Clear();
        var (screen, scaleX, scaleY) = PrepareFor(anchorX, anchorY);
        var area = new Size(screen.Width / scaleX, screen.Height / scaleY);
        var target = new Point((anchorX - screen.X) / scaleX, (anchorY - screen.Y) / scaleY);

        if (_streamNote is null)
        {
            var body = Words(text, Amber, LongWidth);
            body.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var place = PlaceBubble(target, body.DesiredSize, area, Taken, _arrows);
            var tail = new Polygon { Points = Tail(place, target), Fill = Amber };
            Show(tail);
            AddNote(body, place, target, tail);
            _streamNote = _notes[^1];
            _streamWords = (TextBlock)((DockPanel)body.Child).Children[1];
            _hand.Start();
            return;
        }

        _streamWords!.Text = text;
        UpdateStreamLayout(_streamNote, target, area);
    }

    /// <summary>Completes a streamed bubble and starts its reading timer, or draws a normal bubble if nothing streamed.</summary>
    public void FinishStream(string finalText, double anchorX, double anchorY)
    {
        if (_streamClosedByUser) { _streamClosedByUser = false; return; }
        if (_streamNote is not null)
        {
            var (screen, scaleX, scaleY) = PrepareFor(anchorX, anchorY);
            var area = new Size(screen.Width / scaleX, screen.Height / scaleY);
            var target = new Point((anchorX - screen.X) / scaleX, (anchorY - screen.Y) / scaleY);
            if (!string.IsNullOrEmpty(finalText))
            {
                _streamWords!.Text = finalText;
                UpdateStreamLayout(_streamNote, target, area);
            }
            _letters = finalText.Length;
            _shownAt = Environment.TickCount64;
            _forget.Stop();
            _forget.Interval = ReadingTime(_letters);
            if (!_streamNote.Moved) _forget.Start();
            _streamNote = null;
            _streamWords = null;
            return;
        }
        if (!IsVisible && finalText.Length > 0)
            Draw(new Drawing("bubble", anchorX, anchorY, 0, 0, finalText));
    }

    private static void UpdateStreamLayout(Note note, Point target, Size area)
    {
        note.Body.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var place = note.Moved
            ? Inside(new Rect(note.Place.TopLeft, note.Body.DesiredSize), area)
            : PlaceBubble(target, note.Body.DesiredSize, area, []);
        note.Place = place;
        Canvas.SetLeft(note.Body, place.X);
        Canvas.SetTop(note.Body, place.Y);
        if (note.Target is not null && note.Parts.Length > 0 && note.Parts[0] is Polygon tail)
            tail.Points = Tail(place, target);
    }

    /// <summary>Points are physical virtual-desktop pixels on the target monitor.</summary>
    public void Draw(Drawing drawing)
    {
        var (screen, scaleX, scaleY) = PrepareFor(drawing.X, drawing.Y);
        Add(drawing with
            {
                X = (drawing.X - screen.X) / scaleX,
                Y = (drawing.Y - screen.Y) / scaleY,
                X2 = (drawing.X2 - screen.X) / scaleX,
                Y2 = (drawing.Y2 - screen.Y) / scaleY
            },
            new Size(screen.Width / scaleX, screen.Height / scaleY));
        _letters += drawing.Text.Length;
        _shownAt = Environment.TickCount64;
        _forget.Stop();
        _forget.Interval = ReadingTime(_letters);
        if (!_notes.Any(n => n.Moved)) _forget.Start();
        _hand.Start();
    }

    /// <summary>Long enough to notice and read everything that is shown, then it goes away by itself.</summary>
    internal static TimeSpan ReadingTime(int letters) => TimeSpan.FromSeconds(Math.Clamp(6 + letters / 12.0, 8, 120));

    internal void Add(Drawing d, Size screen)
    {
        switch (d.Kind)
        {
            case "bubble": Bubble(d, screen); break;
            case "arrow": Arrow(d, screen); break;
            case "box" or "circle": Frame(d, screen); break;
        }
    }

    private void Bubble(Drawing d, Size screen)
    {
        var color = ColorOf(d);
        var body = Words(d.Text, color);
        body.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var target = new Point(d.X, d.Y);
        var place = PlaceBubble(target, body.DesiredSize, screen, Taken, _arrows);
        var tail = new Polygon { Points = Tail(place, target), Fill = color };
        Show(tail);
        AddNote(body, place, target, tail);
    }

    private static PointCollection Tail(Rect place, Point target)
    {
        // The tail starts under the bubble, so its base is hidden.
        var root = new Point(Math.Clamp(target.X, place.Left + 24, Math.Max(place.Left + 24, place.Right - 24)), Math.Clamp(target.Y, place.Top + 16, Math.Max(place.Top + 16, place.Bottom - 16)));
        var side = target - root;
        if (side.Length <= 1) return [];
        side.Normalize();
        var across = new Vector(-side.Y, side.X) * 9;
        return [root + across, target, root - across];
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
        var color = ColorOf(d);
        Point from = new(d.X, d.Y), to = new(d.X2, d.Y2);
        var along = to - from;
        if (along.Length < 8) return;
        along.Normalize();
        var across = new Vector(-along.Y, along.X);
        var neck = to - along * 20;
        var line = new Line { X1 = from.X, Y1 = from.Y, X2 = neck.X, Y2 = neck.Y, Stroke = color, StrokeThickness = 5, StrokeStartLineCap = PenLineCap.Round, Effect = Shadow() };
        var head = new Polygon { Points = [to, neck + across * 12, neck - across * 12], Fill = color };
        Show(line);
        Show(head);
        // Small pieces along the line, because one rectangle around a slanted arrow would block far too much.
        for (double at = 0, length = (to - from).Length; at <= length; at += 16)
            _arrows.Add(new Rect(from + along * at - new Vector(8, 8), new Size(16, 16)));
        if (d.Text.Length == 0) return;
        var words = Words(d.Text, color);
        words.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        // The words sit behind the arrow's tail.
        Put(words, new Point(from.X - words.DesiredSize.Width / 2 - along.X * (words.DesiredSize.Width / 2 + 10), from.Y - words.DesiredSize.Height / 2 - along.Y * (words.DesiredSize.Height / 2 + 10)), screen, line, head);
    }

    private void Frame(Drawing d, Size screen)
    {
        var color = ColorOf(d);
        var frame = new Rect(new Point(d.X, d.Y), new Point(d.X2, d.Y2));
        Shape shape = d.Kind == "circle" ? new Ellipse() : new Rectangle { RadiusX = 8, RadiusY = 8 };
        (shape.Width, shape.Height, shape.Stroke, shape.StrokeThickness, shape.Effect) = (Math.Max(8, frame.Width), Math.Max(8, frame.Height), color, 4, Shadow());
        Canvas.SetLeft(shape, frame.X);
        Canvas.SetTop(shape, frame.Y);
        Show(shape);
        if (d.Text.Length == 0) return;
        var words = Words(d.Text, color);
        words.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double above = frame.Y - words.DesiredSize.Height - 6;
        Put(words, new Point(frame.X, above >= Edge ? above : frame.Bottom + 6), screen, shape);
    }

    private void Put(Border words, Point at, Size screen, params UIElement[] parts)
    {
        words.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        AddNote(words, Free(Inside(new Rect(at, words.DesiredSize), screen), screen, Taken), null, parts);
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

    private static Brush ColorOf(Drawing d) => Colors.GetValueOrDefault(d.Color, Amber);

    /// <summary>Every text looks the same: a dark bubble, because the page behind it may be any colour. Only its edge has the colour of the drawing.</summary>
    private static Border Words(string text, Brush color, double? maxWidth = null)
    {
        var close = new Border { Background = Brushes.Transparent, Cursor = Cursors.Hand, Padding = new Thickness(8, 0, 2, 4), VerticalAlignment = VerticalAlignment.Top, ToolTip = T("Kapat", "Close"), Child = new TextBlock { Text = "×", FontSize = 18, Foreground = color } };
        DockPanel.SetDock(close, Dock.Right);
        var words = new TextBlock { Text = text, FontSize = 16, Foreground = Ink, MaxWidth = maxWidth ?? (text.Length > 400 ? LongWidth : BubbleWidth), TextWrapping = TextWrapping.Wrap };
        return new Border
        {
            Cursor = Cursors.SizeAll, Background = Paper, BorderBrush = color, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(14), Padding = new Thickness(14, 9, 8, 10), Effect = Shadow(),
            Child = new DockPanel { Children = { close, words } }
        };
    }

    private static DropShadowEffect Shadow() => new() { BlurRadius = 8, ShadowDepth = 1, Opacity = 0.6 };
    private static Brush Frozen(byte a, byte r, byte g, byte b) { var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b)); brush.Freeze(); return brush; }
}
