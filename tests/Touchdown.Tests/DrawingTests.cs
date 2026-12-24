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
    public void Bubble_DoesNotCoverAnArrowToTheSamePoint()
    {
        // The arrow comes from above, so the bubble goes below.
        var place = DrawingLayer.PlaceBubble(new Point(600, 360), new Size(300, 60), Screen, [], [new Rect(590, 280, 16, 16)]);
        Assert.That(place.Top, Is.GreaterThan(360));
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
        Assert.That(DrawingLayer.ReadingTime(5000).TotalSeconds, Is.EqualTo(120));
    }

    [Test]
    public void ABubble_CanBeMovedAndClosed_AndTheOthersStay()
    {
        var layer = new DrawingLayer();
        layer.Add(new Drawing("bubble", 300, 300, 0, 0, "Bir"), Screen);
        layer.Add(new Drawing("arrow", 700, 500, 800, 400, "İki"), Screen);
        var (first, second) = (layer.Notes[0], layer.Notes[1]);
        layer.MoveTo(first, new Point(40, 600));
        Assert.That(first.Place.TopLeft, Is.EqualTo(new Point(40, 600)));
        Assert.That(((System.Windows.Shapes.Polygon)first.Parts[0]).Points, Does.Contain(new Point(300, 300)), "the tail still points at its target");
        layer.Close(first);
        Assert.That(layer.Notes, Is.EqualTo(new[] { second }));
        Assert.That(layer.Drawings.Children, Has.Count.EqualTo(3));
        layer.Close(second);
        Assert.That(layer.Drawings.Children, Is.Empty);
        layer.Close();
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

    /// <summary>
    /// Draws an answer over a picture of a chess game, for the project page. Runs only when TOUCHDOWN_PICTURES names a
    /// folder with that picture (page.png, 1200x720, board from 81,94 with squares of 77).
    /// </summary>
    [Test]
    public void Picture()
    {
        var folder = Environment.GetEnvironmentVariable("TOUCHDOWN_PICTURES");
        if (string.IsNullOrEmpty(folder) || !File.Exists(Path.Combine(folder, "page.png"))) Assert.Ignore("TOUCHDOWN_PICTURES has no page.png");
        var page = BitmapFrame.Create(new Uri(Path.GetFullPath(Path.Combine(folder!, "page.png"))), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        var size = new Size(1200, 720);
        foreach (var language in new[] { Texts.English, Texts.Turkish })
        {
            Texts.Language = language;
            var layer = new DrawingLayer();
            layer.Add(new Drawing("arrow", 273, 287, 402, 345, Texts.T("Siyah at burayı koruyordu", "The black knight guarded this square")), size);
            layer.Add(new Drawing("bubble", 427, 380, 0, 0, Texts.T("Atın e5'teki piyonu aldı ama bu kare korunuyordu. Siyah at da senin atını aldı.", "Your knight took the pawn on e5, but that square was guarded, so the black knight took yours.")), size);
            var canvas = layer.Drawings;
            foreach (UIElement part in canvas.Children) { part.BeginAnimation(UIElement.OpacityProperty, null); part.Opacity = 1; }
            canvas.Background = new ImageBrush(page);
            canvas.Measure(size);
            canvas.Arrange(new Rect(size));
            var picture = new RenderTargetBitmap(2400, 1440, 192, 192, PixelFormats.Pbgra32);
            picture.Render(canvas);
            using var file = File.Create(Path.Combine(folder!, $"drawing-{language}.png"));
            new PngBitmapEncoder { Frames = { BitmapFrame.Create(picture) } }.Save(file);
            layer.Close();
        }
    }
}
