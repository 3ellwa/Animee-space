using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using MySpace.Core.Account;
using MySpace.Core.Library;
using MySpace.Core.Sites;
using MySpace.Services;

namespace MySpace.ViewModels;

/// <summary>Which part of the library a tab shows.</summary>
public enum LibraryView { Watching, Planning, Completed, OnHold, Dropped, Favourites, History }

/// <summary>My Library: your lists on all three services, and the titles you opened most recently.</summary>
public sealed partial class LibraryViewModel : ObservableObject
{
    private readonly LibraryService _library;
    private readonly AccountService _account;
    private List<LibraryItem> _all = [];

    public LibraryViewModel(LibraryService library, AccountService account)
    {
        _library = library;
        _account = account;
    }

    public ObservableCollection<LibraryItem> Items { get; } = [];

    /// <summary>null = every service.</summary>
    [ObservableProperty] public partial Site? Service { get; set; }
    [ObservableProperty] public partial LibraryView View { get; set; } = LibraryView.Watching;
    [ObservableProperty] public partial bool IsLoading { get; set; } = true;
    [ObservableProperty] public partial string Summary { get; set; } = "";
    [ObservableProperty] public partial string EmptyText { get; set; } = "";

    partial void OnServiceChanged(Site? value) => Apply();
    partial void OnViewChanged(LibraryView value) => Apply();

    public bool IsSignedIn => _account.IsSignedIn;

    public string SyncText
    {
        get
        {
            if (!_account.IsSignedIn) return "Signed out: your library is kept on this PC only.";
            var who = $"Signed in as {_account.User!.Name}";
            if (_account.IsOffline) return $"{who} · offline, changes will sync later";
            if (_account.LastSyncError is { } error) return $"{who} · last sync failed: {error}";
            return _account.LastSynced is { } when ? $"{who} · synced {Ui.Ago(when)}" : $"{who} · syncing…";
        }
    }

    public async Task LoadAsync()
    {
        _all = await _library.GetItemsAsync();
        IsLoading = false;
        Apply();
        OnPropertyChanged(nameof(SyncText));
        OnPropertyChanged(nameof(IsSignedIn));
    }

    public Task SyncNowAsync() => _account.SyncAllAsync();

    public void RaiseAccountChanged()
    {
        OnPropertyChanged(nameof(SyncText));
        OnPropertyChanged(nameof(IsSignedIn));
    }

    private void Apply()
    {
        var scope = _all.Where(i => Service is null || i.Site == Service).ToList();
        IEnumerable<LibraryItem> shown = View switch
        {
            LibraryView.Watching => scope.Where(i => i.Entry.Status == ListStatus.Watching),
            LibraryView.Planning => scope.Where(i => i.Entry.Status == ListStatus.Planning),
            LibraryView.Completed => scope.Where(i => i.Entry.Status == ListStatus.Completed),
            LibraryView.OnHold => scope.Where(i => i.Entry.Status == ListStatus.OnHold),
            LibraryView.Dropped => scope.Where(i => i.Entry.Status == ListStatus.Dropped),
            LibraryView.Favourites => scope.Where(i => i.Entry.IsFavourite),
            // History: every title you opened, the last place you were, most recent first.
            _ => scope.Where(i => i.Entry.Episode > 0),
        };
        Items.Clear();
        foreach (var item in shown) Items.Add(item);

        var onList = scope.Count(i => i.Entry.IsOnList);
        Summary = onList == 1 ? "1 title on your lists" : $"{onList} titles on your lists";
        EmptyText = View switch
        {
            LibraryView.History => "Nothing opened yet. Episodes and chapters you start show up here.",
            LibraryView.Favourites => "No favourites yet. Use the heart on a title's page.",
            _ => "Nothing here yet. Add titles from their page with “Add to library”.",
        };
    }
}
