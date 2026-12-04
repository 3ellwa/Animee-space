using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace MySpace.Controls;

/// <summary>
/// A sideways row moved with arrows at its edges, the way streaming apps do it (Netflix, Prime
/// Video, Apple TV): the arrows show while the mouse is on the row and only toward where there is
/// more, and each click moves by the whole cards that fit, so no card is left cut in half.
/// Put the row's items (an ItemsRepeater with a horizontal StackLayout) in <see cref="Body"/>.
/// </summary>
public sealed partial class SideScroller : UserControl
{
    public static readonly DependencyProperty BodyProperty = DependencyProperty.Register(
        nameof(Body), typeof(object), typeof(SideScroller), new PropertyMetadata(null, (d, e) => ((SideScroller)d).Presenter.Content = e.NewValue));

    private bool _pointerOver;

    public SideScroller()
    {
        InitializeComponent();
        // The content's width changes as items load or the window resizes.
        Scroller.SizeChanged += (_, _) => UpdateArrows();
        Presenter.SizeChanged += (_, _) => UpdateArrows();
    }

    public object? Body
    {
        get => GetValue(BodyProperty);
        set => SetValue(BodyProperty, value);
    }

    /// <summary>Moves one page (the whole cards that fit on screen) left or right.</summary>
    public void Page(int direction)
    {
        var pitch = CardPitch();
        var step = pitch > 0
            ? Math.Max(1, Math.Floor(Scroller.ViewportWidth / pitch)) * pitch
            : Scroller.ViewportWidth * 0.85;
        var target = Math.Clamp(Scroller.HorizontalOffset + direction * step, 0, Scroller.ScrollableWidth);
        if (pitch > 0 && target < Scroller.ScrollableWidth) target = Math.Round(target / pitch) * pitch; // line up on a card
        Scroller.ChangeView(target, null, null);
    }

    /// <summary>Width of one card plus the gap after it, from the first card on screen (0 if unknown).</summary>
    private double CardPitch()
    {
        if (Presenter.Content is not ItemsRepeater repeater || repeater.TryGetElement(0) is not FrameworkElement first) return 0;
        var spacing = repeater.Layout is StackLayout stack ? stack.Spacing : 0;
        return first.ActualWidth + first.Margin.Left + first.Margin.Right + spacing;
    }

    private void OnLeft(object sender, RoutedEventArgs e) => Page(-1);
    private void OnRight(object sender, RoutedEventArgs e) => Page(1);

    private void OnPointerEntered(object sender, PointerRoutedEventArgs e) { _pointerOver = true; UpdateArrows(); }
    private void OnPointerExited(object sender, PointerRoutedEventArgs e) { _pointerOver = false; UpdateArrows(); }

    private void OnViewChanged(object? sender, ScrollViewerViewChangedEventArgs e) => UpdateArrows();

    private void UpdateArrows()
    {
        const double edge = 2; // rounding: "at the end" within a couple of pixels
        LeftButton.Visibility = _pointerOver && Scroller.HorizontalOffset > edge ? Visibility.Visible : Visibility.Collapsed;
        RightButton.Visibility = _pointerOver && Scroller.HorizontalOffset < Scroller.ScrollableWidth - edge ? Visibility.Visible : Visibility.Collapsed;
    }
}
