using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using MySpace.ViewModels;

namespace MySpace.Controls;

public sealed partial class TitleRow : UserControl
{
    public static readonly DependencyProperty RowProperty = DependencyProperty.Register(
        nameof(Row), typeof(TitleRowViewModel), typeof(TitleRow), new PropertyMetadata(null, (d, e) => ((TitleRow)d).OnRowChanged(e)));

    public TitleRow() => InitializeComponent();

    public TitleRowViewModel Row
    {
        get => (TitleRowViewModel)GetValue(RowProperty);
        set => SetValue(RowProperty, value);
    }

    /// <summary>Set to show a "See all" button that runs this.</summary>
    public Action? SeeAll
    {
        get => _seeAll;
        set { _seeAll = value; SeeAllButton.Visibility = value is null ? Visibility.Collapsed : Visibility.Visible; }
    }
    private Action? _seeAll;

    public Visibility HasError => Row?.Error is null ? Visibility.Collapsed : Visibility.Visible;

    private void OnRowChanged(DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is TitleRowViewModel old) old.PropertyChanged -= OnRowPropertyChanged;
        if (e.NewValue is TitleRowViewModel row)
        {
            row.PropertyChanged += OnRowPropertyChanged;
            AccentDot.Fill = row.Accent is { } hex ? new SolidColorBrush(Colors.FromHex(hex)) : null;
            AccentDot.Visibility = row.Accent is null ? Visibility.Collapsed : Visibility.Visible;
        }
        Bindings.Update();
    }

    private void OnRowPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TitleRowViewModel.Error)) Bindings.Update();
    }

    private void OnSeeAll(object sender, RoutedEventArgs e) => _seeAll?.Invoke();

    private void OnScrollLeft(object sender, RoutedEventArgs e) => ScrollBy(-1);
    private void OnScrollRight(object sender, RoutedEventArgs e) => ScrollBy(1);

    private void ScrollBy(int direction)
    {
        var step = Math.Max(300, Scroller.ViewportWidth * 0.85);
        Scroller.ChangeView(Math.Max(0, Scroller.HorizontalOffset + direction * step), null, null);
    }
}
