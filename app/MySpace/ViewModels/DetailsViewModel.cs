using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MySpace.Core.Api;
using MySpace.Core.Models;
using MySpace.Core.Sites;
using MySpace.Services;

namespace MySpace.ViewModels;

/// <summary>
/// A title's page. The title itself must load; episodes, seasons and extras load beside it and
/// may fail on their own without hiding the rest.
/// </summary>
public sealed partial class DetailsViewModel : ObservableObject
{
    private readonly SiteApiClient _client;
    private readonly string _id;
    private List<Episode> _allEpisodes = [];

    public DetailsViewModel(SiteApiClient client, string id)
    {
        _client = client;
        _id = id;
        Site = client.Site;
    }

    public SiteInfo Site { get; }
    public string Id => _id;

    [ObservableProperty] public partial Title? Title { get; set; }
    [ObservableProperty] public partial bool IsLoading { get; set; } = true;
    [ObservableProperty] public partial string? Error { get; set; }
    [ObservableProperty] public partial bool IsStale { get; set; }

    public ObservableCollection<string> Facts { get; } = [];
    public ObservableCollection<string> Tags { get; } = [];
    public ObservableCollection<Episode> Episodes { get; } = [];
    public ObservableCollection<SeasonEntry> RelatedSeasons { get; } = [];
    public ObservableCollection<SeasonEntry> TvSeasons { get; } = [];
    public ObservableCollection<Person> Cast { get; } = [];
    public ObservableCollection<Title> Recommendations { get; } = [];
    public ObservableCollection<Title> Related { get; } = [];
    public ObservableCollection<StreamingLink> OfficialLinks { get; } = [];

    [ObservableProperty] public partial bool EpisodesLoading { get; set; }
    [ObservableProperty] public partial string? EpisodesError { get; set; }
    [ObservableProperty] public partial string? EpisodesHeader { get; set; }
    [ObservableProperty] public partial SeasonEntry? SelectedTvSeason { get; set; }
    [ObservableProperty] public partial bool NewestFirst { get; set; }

    public string? AltName => Title is null ? null
        : new[] { Title.NameRomaji, Title.NameNative }.FirstOrDefault(n => !string.IsNullOrWhiteSpace(n) && n != Title.Name);

    [RelayCommand]
    public async Task LoadAsync()
    {
        IsLoading = Title is null;
        Error = null;
        try
        {
            var result = await _client.GetTitleAsync(_id);
            Title = result.Value;
            IsStale = result.IsStale;
            FillFacts(result.Value);
        }
        catch (ApiException error)
        {
            Log.Warn($"{Site.Name} title {_id} failed", error);
            Error = error.Message;
            return;
        }
        finally
        {
            IsLoading = false;
        }
        await Task.WhenAll(LoadEpisodesAsync(), LoadSeasonsAsync(), LoadExtrasAsync());
    }

    private void FillFacts(Title t)
    {
        Facts.Clear();
        void Add(string? fact) { if (!string.IsNullOrWhiteSpace(fact)) Facts.Add(fact); }
        Add(Formats.Label(t.Format));
        Add(t.Year?.ToString());
        Add(Formats.Status(t.Status, Site.Site));
        if (t.ScoreText is { } score) Add($"★ {score}");
        if (t.Duration is > 0) Add(t.Duration >= 60 ? $"{t.Duration / 60} h {t.Duration % 60} min" : $"{t.Duration} min");
        if (t.SeasonCount is > 1) Add($"{t.SeasonCount} seasons");
        Add(t.AgeRating);
        if (t.Studios.Count > 0) Add(string.Join(", ", t.Studios.Take(2)));
        if (t.Broadcast is { Day: { } day, Time: { } time }) Add(Schedule.LocalAirTime(day, time, t.Broadcast.TimeZone));

        Tags.Clear();
        foreach (var tag in t.Genres.Concat(t.Themes).Distinct().Take(12)) Tags.Add(tag);

        Related.Clear();
        foreach (var related in t.Relations.Where(r => r.Id != t.Id).Take(20)) Related.Add(related);

        OfficialLinks.Clear();
        foreach (var link in t.StreamingLinks.Where(l => Uri.TryCreate(l.Url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps))
            OfficialLinks.Add(link);
        OnPropertyChanged(nameof(AltName));
    }

    private async Task LoadEpisodesAsync()
    {
        EpisodesLoading = true;
        EpisodesError = null;
        try
        {
            var list = await _client.GetEpisodesAsync(_id);
            _allEpisodes = list.Value.Episodes;
            ShowEpisodes();
        }
        catch (ApiException error)
        {
            Log.Warn($"{Site.Name} episodes {_id} failed", error);
            EpisodesError = error.Message;
        }
        finally
        {
            EpisodesLoading = false;
        }
    }

    private async Task LoadSeasonsAsync()
    {
        try
        {
            var seasons = (await _client.GetSeasonsAsync(_id)).Value.Seasons;
            if (Site.Site == Core.Sites.Site.Cinemee)
            {
                // cinemee: seasons of this same series, used to filter the episode list.
                foreach (var season in seasons.Where(s => s.SeasonNumber is not null)) TvSeasons.Add(season);
                if (TvSeasons.Count > 1) SelectedTvSeason = TvSeasons[0];
            }
            else
            {
                // animee: the franchise's other entries, in watch order.
                foreach (var season in seasons.Where(s => s.Id != _id)) RelatedSeasons.Add(season);
            }
        }
        catch (ApiException error)
        {
            Log.Warn($"{Site.Name} seasons {_id} failed", error); // the strip simply isn't shown
        }
    }

    private async Task LoadExtrasAsync()
    {
        try
        {
            var extras = (await _client.GetExtrasAsync(_id)).Value;
            foreach (var person in extras.Characters.Take(16)) Cast.Add(person);
            foreach (var title in extras.Recommendations.Take(20)) Recommendations.Add(title);
        }
        catch (ApiException error)
        {
            Log.Warn($"{Site.Name} extras {_id} failed", error); // sections stay hidden
        }
    }

    partial void OnSelectedTvSeasonChanged(SeasonEntry? value) => ShowEpisodes();
    partial void OnNewestFirstChanged(bool value) => ShowEpisodes();

    private void ShowEpisodes()
    {
        IEnumerable<Episode> shown = _allEpisodes;
        if (SelectedTvSeason?.SeasonNumber is { } season) shown = shown.Where(e => e.Season == season);
        if (NewestFirst) shown = shown.Reverse();
        Episodes.Clear();
        foreach (var episode in shown) Episodes.Add(episode);
        var unit = Site.IsReading ? "chapter" : "episode";
        EpisodesHeader = _allEpisodes.Count == 0 ? null
            : _allEpisodes.Count == 1 ? $"1 {unit}" : $"{_allEpisodes.Count} {unit}s";
    }
}
