using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MySpace.Core.Api;
using MySpace.Core.Models;
using MySpace.Core.Sites;
using MySpace.Services;

namespace MySpace.ViewModels;

/// <summary>One service's catalogue: Discover (its lists) and Browse (filters + endless grid).</summary>
public sealed partial class BrowseViewModel : ObservableObject
{
    private readonly SiteApiClient _client;
    private CancellationTokenSource? _cts;
    private int _page;
    private bool _genresLoaded;

    public BrowseViewModel(SiteApiClient client)
    {
        _client = client;
        Site = client.Site;
        Options = BrowseOptions.For(Site.Site);
        Rows = CatalogueLists.For(Site.Site)
            .Select(list => new TitleRowViewModel(list.Label, ct => client.GetListAsync(list.Key, 24, ct)))
            .ToArray();
        Genres.Add(new FilterOption(null, "All genres"));
        SelectedOrder = BrowseOptions.Orders[0];
        SelectedGenre = Genres[0];
        SelectedType = Options.Types.FirstOrDefault();
        SelectedStatus = Options.Statuses.FirstOrDefault();
        Letters = Options.SupportsLetter
            ? [new FilterOption(null, "All"), .. Enumerable.Range('A', 26).Select(c => new FilterOption(((char)c).ToString(), ((char)c).ToString()))]
            : [];
        SelectedLetter = Letters.FirstOrDefault();
    }

    public SiteInfo Site { get; }
    public BrowseOptions Options { get; }
    public IReadOnlyList<TitleRowViewModel> Rows { get; }
    public IReadOnlyList<FilterOption> Orders => BrowseOptions.Orders;
    public ObservableCollection<FilterOption> Genres { get; } = [];
    public IReadOnlyList<FilterOption> Letters { get; }
    public ObservableCollection<Title> Results { get; } = [];

    [ObservableProperty] public partial FilterOption SelectedOrder { get; set; }
    [ObservableProperty] public partial FilterOption SelectedGenre { get; set; }
    [ObservableProperty] public partial FilterOption? SelectedType { get; set; }
    [ObservableProperty] public partial FilterOption? SelectedStatus { get; set; }
    [ObservableProperty] public partial FilterOption? SelectedLetter { get; set; }

    [ObservableProperty] public partial bool IsLoading { get; set; }
    [ObservableProperty] public partial bool HasMore { get; set; }
    [ObservableProperty] public partial string? Error { get; set; }
    [ObservableProperty] public partial bool IsStale { get; set; }
    [ObservableProperty] public partial string? Summary { get; set; }

    public bool BrowseStarted { get; private set; }

    /// <summary>Which tab this service was last left on (each service remembers its own).</summary>
    public bool IsBrowsing { get; set; }

    public Task LoadDiscoverAsync() => Task.WhenAll(Rows.Select(r => r.EnsureLoadedAsync()));

    public async Task EnsureBrowseAsync()
    {
        if (!_genresLoaded) _ = LoadGenresAsync();
        if (!BrowseStarted) await ReloadAsync();
    }

    private async Task LoadGenresAsync()
    {
        _genresLoaded = true;
        try
        {
            var genres = await _client.GetGenresAsync();
            foreach (var name in genres.Value.Genres) Genres.Add(new FilterOption(name, name));
        }
        catch (ApiException error)
        {
            _genresLoaded = false; // tried again next time Browse opens
            Log.Warn($"{Site.Name} genres failed", error);
        }
    }

    partial void OnSelectedOrderChanged(FilterOption value) => FiltersChanged();
    partial void OnSelectedGenreChanged(FilterOption value) => FiltersChanged();
    partial void OnSelectedTypeChanged(FilterOption? value) => FiltersChanged();
    partial void OnSelectedStatusChanged(FilterOption? value) => FiltersChanged();
    partial void OnSelectedLetterChanged(FilterOption? value) => FiltersChanged();

    private void FiltersChanged()
    {
        if (BrowseStarted) _ = ReloadAsync();
    }

    /// <summary>Starts the grid again from page 1 with the current filters.</summary>
    [RelayCommand]
    public async Task ReloadAsync()
    {
        BrowseStarted = true;
        _page = 0;
        Results.Clear();
        HasMore = true;
        await LoadMoreAsync();
    }

    [RelayCommand]
    public async Task LoadMoreAsync()
    {
        if (!HasMore) return;
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        IsLoading = true;
        Error = null;
        try
        {
            var query = new SearchQuery
            {
                Page = _page + 1,
                // A letter on its own sorts by title (the server does the same).
                Order = SelectedLetter?.Value is not null && SelectedOrder.Value == "popular" ? null : SelectedOrder.Value,
                Genre = SelectedGenre?.Value,
                Type = SelectedType?.Value,
                Status = SelectedStatus?.Value,
                Letter = SelectedLetter?.Value is { Length: 1 } l ? l[0] : null,
            };
            var result = await _client.SearchAsync(query, cts.Token);
            if (cts.IsCancellationRequested) return;
            _page = query.Page;
            var known = Results.Select(r => r.Id).ToHashSet();
            foreach (var title in result.Value.Results)
                if (known.Add(title.Id)) Results.Add(title);
            HasMore = result.Value.PageInfo?.HasNextPage ?? false;
            IsStale = result.IsStale;
            Summary = result.Value.PageInfo?.Total is > 0 and var total ? $"{total:N0} titles" : null;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        catch (ApiException error)
        {
            Log.Warn($"{Site.Name} browse failed", error);
            Error = error.Message;
        }
        finally
        {
            if (!cts.IsCancellationRequested) IsLoading = false;
        }
    }
}
