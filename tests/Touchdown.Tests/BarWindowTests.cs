using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Threading;
using Touchdown.UI;

namespace Touchdown.Tests;

/// <summary>Opens the real bar for a moment; sends no mouse or keyboard input.</summary>
[Apartment(ApartmentState.STA)]
public class BarWindowTests
{
    [DllImport("user32.dll")] private static extern bool GetWindowDisplayAffinity(IntPtr window, out uint affinity);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Native.Point point);

    private BarWindow _bar = null!;
    private IntPtr _handle;

    [SetUp]
    public void Open()
    {
        _bar = new BarWindow { ShowActivated = false };
        _bar.Show();
        _handle = new WindowInteropHelper(_bar).Handle;
        Pump(200);
    }

    [TearDown]
    public void Close() => _bar.Close();

    private static void Pump(int ms)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private T Part<T>(string name) where T : FrameworkElement => (T)_bar.FindName(name);

    [Test]
    public void Bar_IsLeftOutOfScreenshots()
    {
        Assert.That(GetWindowDisplayAffinity(_handle, out var affinity));
        Assert.That(affinity, Is.EqualTo(0x11));
    }

    [Test]
    public void AgentClicks_FallThroughTheBar_OnlyWhileItStepsAside()
    {
        Native.GetWindowRect(_handle, out var r);
        var middle = new Native.Point { X = (r.Left + r.Right) / 2, Y = (r.Top + r.Bottom) / 2 };
        Assert.That(WindowFromPoint(middle), Is.EqualTo(_handle));
        using (_bar.StepAside())
            Assert.That(WindowFromPoint(middle), Is.Not.EqualTo(_handle));
        Assert.That(WindowFromPoint(middle), Is.EqualTo(_handle));
    }

    [TestCase("İzin ver", true)]
    [TestCase("Yapma", false)]
    public void Question_ReturnsTheUsersChoice(string button, bool expected)
    {
        _bar.ShowWorking(true);
        var answer = Task.Run(() => _bar.AskAsync("Şuna tıklansın mı?\nSatın al", default));
        Pump(200);
        var panel = Part<StackPanel>("QuestionPanel");
        Assert.That(panel.Visibility, Is.EqualTo(Visibility.Visible));
        Assert.That(answer.IsCompleted, Is.False);
        var choice = panel.Children.OfType<StackPanel>().Single().Children.OfType<Button>().Single(b => (string)b.Content == button);
        choice.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Pump(200);
        Assert.That(answer.IsCompletedSuccessfully);
        Assert.That(answer.Result, Is.EqualTo(expected));
        Assert.That(panel.Visibility, Is.EqualTo(Visibility.Collapsed));
    }

    [Test]
    public void Result_IsShownAndTheBarIsReadyAgain()
    {
        _bar.ShowWorking(true);
        Assert.That(Part<Button>("StopButton").Visibility, Is.EqualTo(Visibility.Visible));
        _bar.ShowResult(new RunResult(Ending.Finished, "Maçı kazandım.", 12, 0.05, TimeSpan.FromSeconds(83)));
        Assert.That(Part<TextBlock>("StatusText").Text, Is.EqualTo("Bitti: Maçı kazandım."));
        Assert.That(Part<TextBlock>("Facts").Text, Is.EqualTo("12. adım  ·  1:23  ·  0,050 dolar"));
        Assert.That(Part<TextBox>("Goal").Visibility, Is.EqualTo(Visibility.Visible));
        Assert.That(Part<Button>("StopButton").Visibility, Is.EqualTo(Visibility.Collapsed));
    }
}
