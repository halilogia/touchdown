using System.Windows;
using System.Windows.Media.Animation;

namespace Touchdown.UI;

/// <summary>Opens and closes a part of the bar smoothly. At once if animations are turned off in Windows.</summary>
internal static class Motion
{
    private static readonly Duration Time = TimeSpan.FromMilliseconds(170);

    public static void Reveal(FrameworkElement part, bool show)
    {
        // The tag holds what was asked for last, because a closing part is still visible.
        if ((part.Tag as bool? ?? part.Visibility == Visibility.Visible) == show) return;
        part.Tag = show;
        part.BeginAnimation(FrameworkElement.MaxHeightProperty, null);
        if (!SystemParameters.ClientAreaAnimation)
        {
            part.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            return;
        }
        double from = part.Visibility == Visibility.Visible ? part.ActualHeight : 0;
        part.Visibility = Visibility.Visible;
        double width = (part.Parent as FrameworkElement)?.ActualWidth ?? 0;
        part.Measure(new Size(width > 0 ? width : double.PositiveInfinity, double.PositiveInfinity));
        var height = new DoubleAnimation(from, show ? part.DesiredSize.Height : 0, Time) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
        height.Completed += (_, _) =>
        {
            if (part.Tag as bool? != show) return;
            part.BeginAnimation(FrameworkElement.MaxHeightProperty, null);
            if (!show) part.Visibility = Visibility.Collapsed;
        };
        part.BeginAnimation(FrameworkElement.MaxHeightProperty, height);
        part.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(show ? 1 : 0, Time));
    }
}
