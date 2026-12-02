using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MySpace.Core.Api;
using MySpace.Core.Models;
using MySpace.Services;

namespace MySpace.ViewModels;

/// <summary>
/// One horizontal row of titles that loads itself. A failure stays inside the row (with Retry),
/// so one service being down never blanks the rest of the page.
/// </summary>
public sealed partial class TitleRowViewModel : ObservableObject
{
    private readonly Func<CancellationToken, Task<ApiResult<TitleList>>> _load;
    private readonly int _max;
    private CancellationTokenSource? _cts;

    public TitleRowViewModel(string header, Func<CancellationToken, Task<ApiResult<TitleList>>> load, int max = 20, string? accent = null)
    {
        Header = header;
        _load = load;
        _max = max;
        Accent = accent;
    }

    public string Header { get; }
    /// <summary>The service colour of the row's header dot, or null for none.</summary>
    public string? Accent { get; }
    public ObservableCollection<Title> Titles { get; } = [];

    [ObservableProperty] public partial bool IsLoading { get; set; }
    [ObservableProperty] public partial string? Error { get; set; }
    [ObservableProperty] public partial bool IsStale { get; set; }
    [ObservableProperty] public partial bool IsEmpty { get; set; }

    public bool HasLoaded { get; private set; }

    [RelayCommand]
    public async Task LoadAsync()
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        IsLoading = Titles.Count == 0;
        Error = null;
        try
        {
            var result = await _load(cts.Token);
            if (cts.IsCancellationRequested) return;
            Titles.Clear();
            foreach (var title in result.Value.Items.Take(_max)) Titles.Add(title);
            IsStale = result.IsStale;
            IsEmpty = Titles.Count == 0;
            HasLoaded = true;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        catch (ApiException error)
        {
            Log.Warn($"row '{Header}' failed", error);
            if (Titles.Count == 0) Error = error.Message;
        }
        finally
        {
            if (!cts.IsCancellationRequested) IsLoading = false;
        }
    }

    /// <summary>Loads only the first time (navigating back to a page shows what it had).</summary>
    public Task EnsureLoadedAsync() => HasLoaded || IsLoading ? Task.CompletedTask : LoadAsync();
}
