using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;

namespace MySpace.Controls;

/// <summary>A row of placeholder posters that softly pulse while a row loads.</summary>
public sealed partial class SkeletonRow : StackPanel
{
    private Storyboard? _pulse;

    public SkeletonRow()
    {
        Orientation = Orientation.Horizontal;
        Spacing = 16;
        for (var i = 0; i < 8; i++)
        {
            var card = new StackPanel { Spacing = 8 };
            card.Children.Add(Block(156, 226, 6));
            card.Children.Add(Block(120, 12, 3));
            card.Children.Add(Block(80, 10, 3));
            Children.Add(card);
        }
        Loaded += (_, _) => Start();
        Unloaded += (_, _) => _pulse?.Stop();
        IsHitTestVisible = false;
        AutomationProperties.SetName(this, "Loading");
    }

    private static Rectangle Block(double width, double height, double radius) => new()
    {
        Width = width, Height = height, RadiusX = radius, RadiusY = radius,
        Fill = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 0x1A, 0x1D, 0x22)),
    };

    private void Start()
    {
        var fade = new DoubleAnimation
        {
            From = 1, To = 0.45, Duration = TimeSpan.FromMilliseconds(900),
            AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        };
        Storyboard.SetTarget(fade, this);
        Storyboard.SetTargetProperty(fade, "Opacity");
        _pulse = new Storyboard();
        _pulse.Children.Add(fade);
        _pulse.Begin();
    }
}
