using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using MySpace.Core.Downloads;
using MySpace.Core.Sites;
using MySpace.Services;

namespace MySpace.Pages;

/// <summary>Everything downloaded or downloading, by title, newest first.</summary>
public sealed partial class DownloadsPage : Page
{
    private readonly DownloadManager _downloads = AppServices.Get<DownloadManager>();
    private readonly DispatcherQueue _ui = DispatcherQueue.GetForCurrentThread();
    private readonly Dictionary<string, Row> _rows = [];

    public DownloadsPage() => InitializeComponent();

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _downloads.Changed += OnChanged;
        _downloads.ListChanged += OnListChanged;
        Build();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _downloads.Changed -= OnChanged;
        _downloads.ListChanged -= OnListChanged;
    }

    private void OnChanged(DownloadRecord record) => _ui.TryEnqueue(() =>
    {
        if (_rows.TryGetValue(record.Folder, out var row)) { row.Show(record); UpdateSummary(); }
        else Build();
    });

    private void OnListChanged() => _ui.TryEnqueue(Build);

    private void Build()
    {
        List.Children.Clear();
        _rows.Clear();
        var items = _downloads.Items;
        EmptyPanel.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        // By title, the title with the newest download first; inside it by number.
        foreach (var group in items.GroupBy(r => (r.Site, r.TitleId)).OrderByDescending(g => g.Max(r => r.Added)))
        {
            var first = group.First();
            List.Children.Add(TitleHeader(first));
            foreach (var record in group.OrderBy(r => r.Number))
            {
                var row = new Row(this, record);
                _rows[record.Folder] = row;
                List.Children.Add(row.Root);
            }
        }
        UpdateSummary();
    }

    private void UpdateSummary()
    {
        var items = _downloads.Items;
        var done = items.Count(r => r.IsDone);
        var active = items.Count(r => r.State is DownloadState.Downloading or DownloadState.Queued);
        var parts = new List<string> { $"{done} downloaded", Size(items.Sum(r => r.Bytes)) + " on this PC" };
        if (active > 0) parts.Insert(1, $"{active} in progress");
        Summary.Text = string.Join(" · ", parts);
    }

    private static UIElement TitleHeader(DownloadRecord record)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Margin = new Thickness(0, 14, 0, 2) };
        var cover = Images.Thumb(record.Cover);
        if (cover is not null)
            panel.Children.Add(new Border { Width = 36, Height = 52, CornerRadius = new CornerRadius(4), Child = new Image { Source = cover, Stretch = Stretch.UniformToFill } });
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var title = new HyperlinkButton { Content = record.TitleName, Padding = new Thickness(0), FontSize = 16 };
        title.Click += (_, _) => { if (SiteInfo.TryParse(record.Site) is { } site) Navigation.ToTitle(site.Site, record.TitleId); };
        text.Children.Add(title);
        text.Children.Add(new TextBlock { Text = SiteInfo.TryParse(record.Site)?.Label ?? "", Style = (Style)Application.Current.Resources["MutedTextStyle"] });
        panel.Children.Add(text);
        return panel;
    }

    private async void OnOpenFolder(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(_downloads.Folder.Root);
        await Windows.System.Launcher.LaunchFolderPathAsync(_downloads.Folder.Root);
    }

    internal static string Size(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.0} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0} MB",
        >= 1L << 10 => $"{bytes / 1024.0:0} KB",
        _ => "0 MB",
    };

    /// <summary>One download's row: name, state, progress and its buttons.</summary>
    private sealed class Row
    {
        private readonly DownloadsPage _page;
        private readonly TextBlock _name = new() { VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _state = new() { TextWrapping = TextWrapping.Wrap };
        private readonly ProgressBar _bar = new() { Maximum = 1, Margin = new Thickness(0, 6, 0, 0) };
        private readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        private DownloadRecord _record;

        public Grid Root { get; } = new()
        {
            Padding = new Thickness(16, 10, 12, 10),
            CornerRadius = new CornerRadius(8),
            ColumnSpacing = 16,
        };

        public Row(DownloadsPage page, DownloadRecord record)
        {
            _page = page;
            _record = record;
            Root.Background = (Brush)Application.Current.Resources["GraphiteBrush"];
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _state.Style = (Style)Application.Current.Resources["MutedTextStyle"];
            var left = new StackPanel { Spacing = 2 };
            left.Children.Add(_name);
            left.Children.Add(_state);
            left.Children.Add(_bar);
            Root.Children.Add(left);
            Grid.SetColumn(_buttons, 1);
            Root.Children.Add(_buttons);
            Show(record);
        }

        public void Show(DownloadRecord record)
        {
            var stateChanged = record.State != _record.State || _buttons.Children.Count == 0;
            _record = record;
            _name.Text = record.Label;
            var quality = record.Kind == DownloadKind.Episode && record.Height is { } h ? $"{h}p · " : "";
            var audio = record.Kind != DownloadKind.Episode || !record.IsDone ? ""
                : record.SourceId == "anime4up" ? "Arabic subtitles · "
                : record.HasDub ? "Japanese and English audio · " : "Japanese audio · ";
            _state.Text = record.State switch
            {
                DownloadState.Done => $"{quality}{audio}{Size(record.Bytes)}",
                DownloadState.Downloading => record.Parts > 0 ? $"Downloading · {record.Fraction:P0} · {Size(record.Bytes)}" : "Starting…",
                DownloadState.Queued => "Waiting",
                DownloadState.Paused => record.Parts > 0 ? $"Paused at {record.Fraction:P0}" : "Paused",
                _ => "Failed: " + (record.Error ?? "something went wrong"),
            };
            _bar.Visibility = record.State is DownloadState.Downloading or DownloadState.Paused or DownloadState.Queued ? Visibility.Visible : Visibility.Collapsed;
            _bar.Value = record.Fraction;
            _bar.ShowPaused = record.State == DownloadState.Paused;
            _bar.IsIndeterminate = record.State == DownloadState.Downloading && record.Parts == 0;
            if (stateChanged) BuildButtons();
        }

        private void BuildButtons()
        {
            _buttons.Children.Clear();
            var record = _record;
            var manager = _page._downloads;
            switch (record.State)
            {
                case DownloadState.Done:
                    AddButton(record.Kind == DownloadKind.Episode ? "Play" : "Read", accent: true, () =>
                    {
                        if (SiteInfo.TryParse(record.Site) is { } site) Navigation.ToEpisode(site.Site, record.TitleId, record.Number);
                    });
                    break;
                case DownloadState.Downloading or DownloadState.Queued:
                    AddButton("Pause", accent: false, () => manager.Pause(record));
                    break;
                default:
                    AddButton(record.State == DownloadState.Failed ? "Try again" : "Resume", accent: false, () => manager.Resume(record));
                    break;
            }
            AddButton("Delete", accent: false, async () =>
            {
                var dialog = new ContentDialog
                {
                    Title = $"Delete {record.Label}?",
                    Content = $"{record.TitleName}: the downloaded files ({Size(record.Bytes)}) are removed from this PC. Your progress stays.",
                    PrimaryButtonText = "Delete",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Close,
                    XamlRoot = _page.XamlRoot,
                };
                if (await dialog.ShowAsync() == ContentDialogResult.Primary) await manager.DeleteAsync(record);
            });
        }

        private void AddButton(string text, bool accent, Action click)
        {
            var button = new Button { Content = text };
            if (accent) button.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
            button.Click += (_, _) => click();
            _buttons.Children.Add(button);
        }
    }
}
