using System.Windows;
using System.Windows.Media;

namespace Touchdown.UI;

/// <summary>Shows how loud the last moments were, so the user sees that the microphone hears them.</summary>
internal sealed class SoundWave : FrameworkElement
{
    private const double Bar = 3, Step = 6;
    private static readonly Brush Amber = FrozenAmber();
    private readonly Queue<double> _levels = new();

    private static Brush FrozenAmber()
    {
        var brush = new SolidColorBrush(Color.FromRgb(0xF2, 0xB8, 0x4B));
        brush.Freeze();
        return brush;
    }

    public void Add(double level)
    {
        _levels.Enqueue(Math.Clamp(level, 0, 1));
        while (_levels.Count > (int)(Width / Step)) _levels.Dequeue();
        InvalidateVisual();
    }

    public void Clear() { _levels.Clear(); InvalidateVisual(); }

    protected override void OnRender(DrawingContext drawing)
    {
        // The newest sound is on the right; a quiet room is a row of dots.
        int count = (int)(ActualWidth / Step), empty = count - _levels.Count;
        var levels = _levels.ToArray();
        for (int i = 0; i < count; i++)
        {
            double height = Math.Max(Bar, i < empty ? 0 : levels[i - empty] * ActualHeight);
            drawing.DrawRoundedRectangle(Amber, null, new Rect(i * Step, (ActualHeight - height) / 2, Bar, height), Bar / 2, Bar / 2);
        }
    }
}
