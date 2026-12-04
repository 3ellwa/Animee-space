using MySpace.Core.Api;
using MySpace.Core.Downloads;
using MySpace.Core.Models;
using MySpace.Core.Playback;
using MySpace.Core.Sites;

namespace MySpace.Services;

/// <summary>
/// The download queue: episodes (from Sora only) and manga chapters, one at a time, in the order
/// they were added. Lives for the whole app, so downloads go on while you browse or while my space
/// sits in the tray. What was downloading when the app closed carries on at the next start.
/// Events come from background threads; pages move them to the UI thread themselves.
/// </summary>
public sealed class DownloadManager
{
    /// <summary>The only server episodes are downloaded from.</summary>
    public const string EpisodeSourceId = "kickassanime";
    private static readonly TimeSpan ProgressEvery = TimeSpan.FromMilliseconds(300);
    private const long MinimumFreeSpace = 1L * 1024 * 1024 * 1024;

    private readonly DownloadFolder _folder;
    private readonly EpisodeDownloader _episodes;
    private readonly ChapterDownloader _chapters;
    private readonly PlaybackSources _sources;
    private readonly SiteClients _sites;
    private readonly Lock _gate = new();
    private readonly List<DownloadRecord> _items = [];
    private readonly SemaphoreSlim _wake = new(0);
    private DownloadRecord? _running;
    private CancellationTokenSource? _runningCts;
    private Task? _runningTask;
    private bool _started;

    public DownloadManager(DownloadFolder folder, HttpClient http, PlaybackSources sources, SiteClients sites)
    {
        _folder = folder;
        _episodes = new EpisodeDownloader(http);
        _chapters = new ChapterDownloader(http);
        _sources = sources;
        _sites = sites;
    }

    public DownloadFolder Folder => _folder;

    /// <summary>A download's state or progress changed (a copy of it).</summary>
    public event Action<DownloadRecord>? Changed;

    /// <summary>Downloads were added or removed.</summary>
    public event Action? ListChanged;

    public IReadOnlyList<DownloadRecord> Items
    {
        get { lock (_gate) return [.. _items.Select(r => r.Copy())]; }
    }

    public DownloadRecord? Find(Site site, string titleId, DownloadKind kind, int number)
    {
        var name = SiteInfo.Of(site).Name;
        lock (_gate) return _items.FirstOrDefault(r => r.Site == name && r.TitleId == titleId && r.Kind == kind && r.Number == number)?.Copy();
    }

    /// <summary>Reads what's on disk and starts the queue. Interrupted downloads carry on.</summary>
    public void Start()
    {
        lock (_gate)
        {
            if (_started) return;
            _started = true;
            foreach (var record in _folder.All())
            {
                if (record.State == DownloadState.Downloading) record.State = DownloadState.Queued;
                _items.Add(record);
            }
        }
        _ = Task.Run(WorkAsync);
        if (Items.Any(r => r.State == DownloadState.Queued)) _wake.Release();
    }

    // ---------- adding ----------

    public DownloadRecord AddEpisode(Title title, AnimeTitle match, int episode, string label, int? maxHeight)
    {
        var record = NewRecord(Site.Animee, title, DownloadKind.Episode, episode, label);
        record.SourceId = EpisodeSourceId;
        record.Match = SavedTitle.From(match);
        record.MaxHeight = maxHeight;
        return Add(record);
    }

    public DownloadRecord AddChapter(Title title, Episode chapter, bool fullQuality, string? credit)
    {
        var record = NewRecord(Site.Mangee, title, DownloadKind.Chapter, chapter.Number, chapter.ShortLabel);
        record.FullQuality = fullQuality;
        record.Credit = credit;
        return Add(record);
    }

    private DownloadRecord NewRecord(Site site, Title title, DownloadKind kind, int number, string label) => new()
    {
        Kind = kind,
        Site = SiteInfo.Of(site).Name,
        TitleId = title.Id,
        TitleName = title.DisplayName,
        Cover = title.Cover,
        Format = title.Format,
        Year = title.Year,
        Number = number,
        Label = label,
        State = DownloadState.Queued,
        Added = DateTimeOffset.UtcNow,
        Folder = _folder.FolderFor(site, title.Id, kind, number),
    };

    private DownloadRecord Add(DownloadRecord record)
    {
        lock (_gate)
        {
            var existing = _items.FirstOrDefault(r => r.Folder == record.Folder);
            if (existing is not null)
            {
                // Already there: a stopped or failed one is simply started again.
                if (existing.State is DownloadState.Paused or DownloadState.Failed) existing.State = DownloadState.Queued;
                record = existing;
            }
            else _items.Add(record);
            Save(record);
        }
        ListChanged?.Invoke();
        _wake.Release();
        return record.Copy();
    }

    // ---------- controls ----------

    public void Pause(DownloadRecord which) => Control(which, record =>
    {
        if (record.State is DownloadState.Queued or DownloadState.Downloading) record.State = DownloadState.Paused;
    });

    public void Resume(DownloadRecord which) => Control(which, record =>
    {
        if (record.State is DownloadState.Paused or DownloadState.Failed) { record.State = DownloadState.Queued; record.Error = null; }
    });

    /// <summary>Stops it if it's downloading and removes its files.</summary>
    public async Task DeleteAsync(DownloadRecord which)
    {
        DownloadRecord? record;
        Task? stopping = null;
        lock (_gate)
        {
            record = _items.FirstOrDefault(r => r.Folder == which.Folder);
            if (record is null) return;
            _items.Remove(record);
            if (_running == record) { _runningCts?.Cancel(); stopping = _runningTask; }
        }
        if (stopping is not null) { try { await stopping; } catch { /* stopped */ } }
        try { _folder.Delete(record); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Log.Warn($"downloads: couldn't delete {record.Folder}", error); }
        ListChanged?.Invoke();
    }

    private void Control(DownloadRecord which, Action<DownloadRecord> change)
    {
        DownloadRecord? record;
        lock (_gate)
        {
            record = _items.FirstOrDefault(r => r.Folder == which.Folder);
            if (record is null) return;
            change(record);
            if (_running == record && record.State != DownloadState.Downloading) _runningCts?.Cancel();
            Save(record);
        }
        Changed?.Invoke(record.Copy());
        _wake.Release();
    }

    // ---------- the queue ----------

    private async Task WorkAsync()
    {
        while (true)
        {
            DownloadRecord? next;
            lock (_gate) next = _items.Where(r => r.State == DownloadState.Queued).OrderBy(r => r.Added).FirstOrDefault();
            if (next is null) { await _wake.WaitAsync(); continue; }

            var cts = new CancellationTokenSource();
            lock (_gate)
            {
                next.State = DownloadState.Downloading;
                next.Error = null;
                _running = next;
                _runningCts = cts;
                Save(next);
            }
            Changed?.Invoke(next.Copy());
            var task = RunAsync(next, cts.Token);
            lock (_gate) _runningTask = task;
            await task;
            lock (_gate) { _running = null; _runningCts = null; _runningTask = null; }
            cts.Dispose();
        }
    }

    private async Task RunAsync(DownloadRecord record, CancellationToken ct)
    {
        // The work happens on a copy; the shared record takes its results under the lock.
        var work = record.Copy();
        var lastReport = DateTime.MinValue;
        var progress = new Progress(p =>
        {
            lock (_gate)
            {
                record.Parts = p.Total;
                record.PartsDone = p.Done;
                record.Bytes = p.Bytes;
            }
            if (DateTime.UtcNow - lastReport < ProgressEvery && p.Done < p.Total) return;
            lastReport = DateTime.UtcNow;
            Changed?.Invoke(Copy(record));
        });
        try
        {
            if (new DriveInfo(Path.GetPathRoot(_folder.Root)!).AvailableFreeSpace < MinimumFreeSpace)
                throw new PlaybackException("There's less than 1 GB free on this drive.");
            if (work.Kind == DownloadKind.Episode) await RunEpisodeAsync(work, progress, ct);
            else await RunChapterAsync(work, progress, ct);
            lock (_gate)
            {
                CopyResults(work, record);
                record.State = DownloadState.Done;
                record.Finished = DateTimeOffset.UtcNow;
                if (_items.Contains(record)) Save(record);
            }
            Log.Info($"downloads: {record.Site} {record.TitleId} {record.Kind} {record.Number} done ({record.Bytes / 1048576} MB)");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            lock (_gate)
            {
                if (record.State == DownloadState.Downloading) record.State = DownloadState.Paused;
                if (_items.Contains(record)) Save(record);
            }
        }
        catch (Exception error)
        {
            var message = error switch
            {
                PlaybackException or ApiException => error.Message,
                IOException => "The file couldn't be saved: " + error.Message,
                _ => "Something went wrong.",
            };
            Log.Warn($"downloads: {record.Site} {record.TitleId} {record.Kind} {record.Number} failed", error);
            lock (_gate)
            {
                record.State = DownloadState.Failed;
                record.Error = message;
                if (_items.Contains(record)) Save(record);
            }
        }
        Changed?.Invoke(Copy(record));
    }

    private async Task RunEpisodeAsync(DownloadRecord work, IProgress<DownloadProgress> progress, CancellationToken ct)
    {
        var source = _sources.For(Site.Animee).FirstOrDefault(s => s.Id == EpisodeSourceId)
            ?? throw new PlaybackException("Episodes can't be downloaded right now.");
        var match = work.Match?.ToAnimeTitle() ?? throw new PlaybackException("This download is missing its title details. Delete it and download again.");
        var stream = await source.GetStreamAsync(match, work.Number, dub: false, ct);
        if (stream.Embed is not null) throw new PlaybackException("This episode can't be downloaded.");
        await _episodes.RunAsync(stream, work, progress, ct);
    }

    private async Task RunChapterAsync(DownloadRecord work, IProgress<DownloadProgress> progress, CancellationToken ct)
    {
        var site = _sites[Site.Mangee];
        async Task<IReadOnlyList<string>> Pages(bool fresh, CancellationToken token)
            => (await site.GetChapterPagesAsync($"{work.TitleId}:{work.Number}", work.FullQuality, fresh, token)).Value.Pages;
        await _chapters.RunAsync(Pages, work, progress, ct);
    }

    private static void CopyResults(DownloadRecord from, DownloadRecord to)
    {
        to.Parts = from.Parts;
        to.PartsDone = from.PartsDone;
        to.Bytes = from.Bytes;
        to.Height = from.Height;
        to.AudioLanguages = from.AudioLanguages;
        to.HasDub = from.HasDub;
        to.Subtitles = from.Subtitles;
        to.Skips = from.Skips;
        to.Pages = from.Pages;
    }

    private DownloadRecord Copy(DownloadRecord record)
    {
        lock (_gate) return record.Copy();
    }

    private void Save(DownloadRecord record)
    {
        try { _folder.Save(record); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Log.Warn($"downloads: couldn't save {record.Folder}", error); }
    }

    /// <summary>Reports straight away on the thread that reports (System.Progress posts to a context).</summary>
    private sealed class Progress(Action<DownloadProgress> report) : IProgress<DownloadProgress>
    {
        public void Report(DownloadProgress value) => report(value);
    }
}
