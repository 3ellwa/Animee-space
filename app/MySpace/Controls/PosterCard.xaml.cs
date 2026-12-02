using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MySpace.Core.Models;
using MySpace.Services;

namespace MySpace.Controls;

public sealed partial class PosterCard : UserControl
{
    public static readonly DependencyProperty ItemProperty = DependencyProperty.Register(
        nameof(Item), typeof(Title), typeof(PosterCard), new PropertyMetadata(null, (d, _) => ((PosterCard)d).Bindings.Update()));

    public PosterCard() => InitializeComponent();

    public Title Item
    {
        get => (Title)GetValue(ItemProperty);
        set => SetValue(ItemProperty, value);
    }

    public Visibility HasScore => Item?.ScoreText is null ? Visibility.Collapsed : Visibility.Visible;
    public string ScoreLabel => Item?.ScoreText is { } s ? $"★ {s}" : "";

    private void OnClick(object sender, RoutedEventArgs e)
    {
        if (Item is { } title) Navigation.ToTitle(title.Site, title.Id);
    }
}
