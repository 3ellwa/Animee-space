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

    public static readonly DependencyProperty ResumeProperty = DependencyProperty.Register(
        nameof(Resume), typeof(bool), typeof(LibraryCard), new PropertyMetadata(false));

    public LibraryCard() => InitializeComponent();

    /// <summary>Clicking goes straight back into the episode (Continue row) instead of the title page.</summary>
    public bool Resume
    {
        get => (bool)GetValue(ResumeProperty);
        set => SetValue(ResumeProperty, value);
    }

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
        if (Item is not { } item) return;
        if (Resume && item.Site == Core.Sites.Site.Animee && item.Entry.Episode > 0) Navigation.ToPlayer(item.Site, item.Id, item.Entry.Episode);
        else Navigation.ToTitle(item.Site, item.Id);
    }
}
