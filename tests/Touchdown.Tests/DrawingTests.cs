using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Touchdown.UI;

namespace Touchdown.Tests;

[Apartment(ApartmentState.STA)]
public class DrawingTests
{
    [DllImport("user32.dll")] private static extern bool GetWindowDisplayAffinity(IntPtr window, out uint affinity);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Native.Point point);

    private static readonly Size Screen = new(1280, 720);

    [TestCase(640, 400)]
    [TestCase(5, 5)]
    [TestCase(1275, 715)]
    [TestCase(640, 2)]
    public void Bubble_StaysOnTheScreen_AndDoesNotCoverWhatItExplains(double x, double y)
    {
        var place = DrawingLayer.PlaceBubble(new Point(x, y), new Size(300, 120), Screen, []);
        Assert.That(new Rect(Screen).Contains(place));
        Assert.That(place.Contains(new Point(x, y)), Is.False);
    }

    [Test]
    public void Bubbles_DoNotCoverEachOther()
    {
        var first = DrawingLayer.PlaceBubble(new Point(600, 400), new Size(300, 120), Screen, []);
        var second = DrawingLayer.PlaceBubble(new Point(640, 410), new Size(300, 120), Screen, [first]);
        Assert.That(first.IntersectsWith(second), Is.False);
    }

    [Test]
    public void Labels_DoNotCoverEachOther()
    {
        // The chess answer with four arrows from nearby squares.
        var taken = new List<Rect>();
        for (int i = 0; i < 4; i++)
        {
            var place = DrawingLayer.Free(new Rect(500, 600 + i * 5, 200, 40), Screen, taken);
            Assert.That(taken.Any(place.IntersectsWith), Is.False);
            Assert.That(new Rect(Screen).Contains(place));
            taken.Add(place);
        }
    }

    [Test]
    public void Drawings_StayLongEnoughToRead_ButNotForever()
    {
        Assert.That(DrawingLayer.ReadingTime(0).TotalSeconds, Is.EqualTo(8));
        Assert.That(DrawingLayer.ReadingTime(120).TotalSeconds, Is.EqualTo(16));
        Assert.That(DrawingLayer.ReadingTime(5000).TotalSeconds, Is.EqualTo(30));
    }

    [Test, NonParallelizable]
    public void Drawings_AreHiddenFromScreenshots_TakeNoClicks_AndCanBeCleared()
    {
        var layer = new DrawingLayer();
        try
        {
            layer.Draw(new Drawing("bubble", 500, 500, 0, 0, "Deneme"));
            var handle = new WindowInteropHelper(layer).Handle;
            Assert.That(GetWindowDisplayAffinity(handle, out var affinity));
            Assert.That(affinity, Is.EqualTo(0x11));
            Assert.That(WindowFromPoint(new Native.Point { X = 500, Y = 440 }), Is.Not.EqualTo(handle));
            Assert.That(layer.Drawings.Children, Is.Not.Empty);
            layer.Clear();
            Assert.That(layer.Drawings.Children, Is.Empty);
            Assert.That(layer.IsVisible, Is.False);
        }
        finally { layer.Close(); }
    }

    /// <summary>Draws an example on a made-up page. Runs only when TOUCHDOWN_PICTURES names a folder.</summary>
    [Test]
    public void Picture()
    {
        var folder = Environment.GetEnvironmentVariable("TOUCHDOWN_PICTURES");
        if (string.IsNullOrEmpty(folder)) Assert.Ignore("TOUCHDOWN_PICTURES is not set");
        foreach (var language in new[] { Texts.English, Texts.Turkish })
        {
            Texts.Language = language;
            var layer = new DrawingLayer();
            layer.Add(new Drawing("box", 80, 150, 330, 200, Texts.T("1. Boyut alanı", "1. Size field")), Screen);
            layer.Add(new Drawing("arrow", 640, 330, 340, 178, Texts.T("Buraya 800 yaz", "Type 800 here")), Screen);
            layer.Add(new Drawing("bubble", 980, 560, 0, 0, Texts.T("2. Sonra Kaydet'e bas. Asıl resim değişmez, küçük bir kopya oluşur.", "2. Then press Save. The original stays as it is, a smaller copy is made.")), Screen);
            var canvas = layer.Drawings;
            foreach (UIElement part in canvas.Children) { part.BeginAnimation(UIElement.OpacityProperty, null); part.Opacity = 1; }
            canvas.Background = new SolidColorBrush(Color.FromRgb(0xE9, 0xEC, 0xEF));
            canvas.Measure(Screen);
            canvas.Arrange(new Rect(Screen));
            var picture = new RenderTargetBitmap(1280, 720, 96, 96, PixelFormats.Pbgra32);
            picture.Render(canvas);
            using var file = File.Create(Path.Combine(folder!, $"drawing-{language}.png"));
            new PngBitmapEncoder { Frames = { BitmapFrame.Create(picture) } }.Save(file);
            layer.Close();
        }
    }
}
