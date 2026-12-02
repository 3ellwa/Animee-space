using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using MySpace.Core.Search;
using MySpace.Services;

namespace MySpace.Pages;

/// <summary>One search across animee, cinemee and mangee; each service answers on its own.</summary>
public sealed partial class SearchPage : Page
{
    private CancellationTokenSource? _cts;

    public SearchPage() => InitializeComponent();

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        var text = e.Parameter as string ?? "";
        QueryText.Text = text;
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        LoadingRow.Visibility = Visibility.Visible;
        try
        {
            var results = await AppServices.Get<GlobalSearch>().SearchAsync(text, cts.Token);
            if (cts.IsCancellationRequested) return;
            // Services that found something come first; ones with nothing are left out unless they failed.
            var shown = results.Where(r => r.Titles.Count > 0 || r.Error is not null).OrderByDescending(r => r.Titles.Count > 0).ToList();
            Groups.ItemsSource = shown;
            NothingFound.Text = $"Nothing on animee, cinemee or mangee matches \"{text}\".";
            NothingFound.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        finally
        {
            if (!cts.IsCancellationRequested) LoadingRow.Visibility = Visibility.Collapsed;
        }
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _cts?.Cancel();
        base.OnNavigatedFrom(e);
    }
}
