using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using MySpace.Services;

namespace MySpace.Controls;

/// <summary>A title from your library: poster, service dot, progress bar and where you are.</summary>
public sealed partial class LibraryCard : UserControl
{
    public static readonly DependencyProperty ItemProperty = DependencyProperty.Register(
        nameof(Item), typeof(LibraryItem), typeof(LibraryCard), new PropertyMetadata(null, (d, _) => ((LibraryCard)d).Refresh()));

    public LibraryCard() => InitializeComponent();

    public LibraryItem Item
    {
        get => (LibraryItem)GetValue(ItemProperty);
        set => SetValue(ItemProperty, value);
    }

    public Visibility ProgressVisibility => Item?.HasProgress == true ? Visibility.Visible : Visibility.Collapsed;
    public string AccessibleName => Item is null ? "" : $"{Item.Name}, {Item.Service.Label}, {Item.Subtitle}";

    private void Refresh()
    {
        Bindings.Update();
        if (Item is null) return;
        ServiceDot.Fill = new SolidColorBrush(Colors.FromHex(Item.Service.AccentHex));
        ProgressFill.Width = (double)Application.Current.Resources["PosterWidth"] * Item.Progress;
    }

    private void OnClick(object sender, RoutedEventArgs e)
    {
        if (Item is { } item) Navigation.ToTitle(item.Site, item.Id);
    }
}
