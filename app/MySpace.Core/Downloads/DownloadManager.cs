using MySpace.Core.Api;
using MySpace.Core.Library;
using MySpace.Core.Models;
using MySpace.Core.Playback;
using MySpace.Core.Sites;

namespace MySpace.Core.Downloads;

/// <summary>
/// The download queue: episodes and manga chapters, one at a time, in the order they were added.
/// Lives for the whole app, so downloads go on while you browse or while my space sits in the tray.
/// What was downloading when the app closed carries on at the next start. Events come from
/// background threads; pages move them to the UI thread themselves.
/// </summary>
public sealed class DownloadManager
{
    private static readonly TimeSpan ProgressEvery = TimeSpan.FromMilliseconds(300);

    private readonly DownloadFolder _folder;
    private readonly EpisodeDownloader _episodes;
    private readonly ChapterDownloader _chapters;
    private readonly Func<DownloadRecord, CancellationToken, Task<PlaybackStream>> _episodeStream;
    private readonly Func<DownloadRecord, bool, CancellationToken, Task<IReadOnlyList<string>>> _chapterPages;
    private readonly Action<string, Exception?> _log;
    private readonly Lock _gate = new();
    private readonly List<DownloadRecord> _items = [];
    private readonly SemaphoreSlim _wake = new(0);
    private DownloadRecord? _running;
    private CancellationTokenSource? _runningCts;
    private Task? _runningTask;
    private bool _started;

    /// <param name="episodeStream">Finds the stream to save for an episode download (from its saved title).</param>
    /// <param name="chapterPages">A chapter's page addresses; fresh=true asks for new ones.</param>
    public DownloadManager(DownloadFolder folder, EpisodeDownloader episodes, ChapterDownloader chapters,
        Func<DownloadRecord, CancellationToken, Task<PlaybackStream>> episodeStream,
        Func<DownloadRecord, bool, CancellationToken, Task<IReadOnlyList<string>>> chapterPages,
        Action<string, Exception?>? log = null)
    {
        _folder = folder;
        _episodes = episodes;
        _chapters = chapters;
        _episodeStream = episodeStream;
        _chapterPages = chapterPages;
        _log = log ?? ((_, _) => { });
    }

    public DownloadFolder Folder => _folder;

    /// <summary>Free space needed before a download starts.</summary>
    public long EpisodeFreeSpace { get; init; } = 1L << 30;
    public long ChapterFreeSpace { get; init; } = 100L << 20;

    /// <summary>A download's state or progress changed (a copy of it).</summary>
    public event Action<DownloadRecord>? Changed;

    /// <summary>Downloads were added or removed.</summary>
    public event Action? ListChanged;

    /// <summary>
    /// The queue has nothing left to do, and these finished since it last had nothing to do
    /// (one notice for a batch, not one per episode). Not raised when none finished.
    /// </summary>
    public event Action<IReadOnlyList<DownloadRecord>>? BatchFinished;

    private readonly List<DownloadRecord> _finishedInBatch = [];

    /// <summary>The queue has nothing left to download (what's left is done, paused or failed).</summary>
    public event Action? Idle;

    /// <summary>True while something is downloading or waiting to.</summary>
    public bool IsBusy
    {
        get { lock (_gate) return _running is not null || _items.Any(r => r.State == DownloadState.Queued); }
    }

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
        var onDisk = _folder.All();
        lock (_gate)
        {
            if (_started) return;
            _started = true;
            foreach (var record in onDisk)
            {
                if (record.State == DownloadState.Downloading) record.State = DownloadState.Queued;
                if (!_items.Any(r => r.Folder == record.Folder)) _items.Add(record);
            }
        }
        ListChanged?.Invoke();
        _ = Task.Run(WorkAsync);
    }

    // ---------- adding ----------

    public DownloadRecord AddEpisode(Title title, AnimeTitle match, int episode, string label, int? maxHeight, string sourceId)
    {
        var record = NewRecord(Site.Animee, title, DownloadKind.Episode, episode, label);
        record.SourceId = sourceId;
        record.Match = SavedTitle.From(match);
        record.MaxHeight = maxHeight;
        return Add(record);
    }

    public DownloadRecord AddChapter(Title title, Episode chapter, bool fullQuality, string? credit)
        => Add(ChapterRecord(title, chapter, fullQuality, credit));

    /// <summary>Many episodes at once (a whole series): one list change, not one per episode.</summary>
    public void AddEpisodes(Title title, AnimeTitle match, IEnumerable<int> episodes, int? maxHeight, string sourceId)
        => AddMany(episodes.Select(n =>
        {
            var record = NewRecord(Site.Animee, title, DownloadKind.Episode, n, $"Episode {n}");
            record.SourceId = sourceId;
            record.Match = SavedTitle.From(match);
            record.MaxHeight = maxHeight;
            return record;
        }));

    /// <summary>Many chapters at once, each with its credit line.</summary>
    public void AddChapters(Title title, IEnumerable<(Episode Chapter, string? Credit)> chapters, bool fullQuality)
        => AddMany(chapters.Select(c => ChapterRecord(title, c.Chapter, fullQuality, c.Credit)));

    private DownloadRecord ChapterRecord(Title title, Episode chapter, bool fullQuality, string? credit)
    {
        var record = NewRecord(Site.Mangee, title, DownloadKind.Chapter, chapter.Number, chapter.ShortLabel);
        record.FullQuality = fullQuality;
        record.Credit = credit;
        return record;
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
        lock (_gate) record = Put(record);
        ListChanged?.Invoke();
        _wake.Release();
        return Copy(record);
    }

    private void AddMany(IEnumerable<DownloadRecord> records)
    {
        var any = false;
        foreach (var record in records)
        {
            lock (_gate) Put(record);
            any = true;
        }
        if (!any) return;
        ListChanged?.Invoke();
        _wake.Release();
    }

    /// <summary>Adds or restarts one (under the lock); returns the record kept.</summary>
    private DownloadRecord Put(DownloadRecord record)
    {
        var existing = _items.FirstOrDefault(r => r.Folder == record.Folder);
        if (existing is not null)
        {
            // Already there: a stopped or failed one is simply started again.
            if (existing.State is DownloadState.Paused or DownloadState.Failed) { existing.State = DownloadState.Queued; existing.Error = null; }
            record = existing;
        }
        else _items.Add(record);
        Save(record);
        return record;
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
        CancellationTokenSource? cancel = null;
        lock (_gate)
        {
            record = _items.FirstOrDefault(r => r.Folder == which.Folder);
            if (record is null) return;
            _items.Remove(record);
            if (_running == record) { cancel = _runningCts; stopping = _runningTask; }
        }
        // Outside the lock: cancelling runs the download's endings right here, and the queue may
        // move on to the next one before Cancel returns.
        TryCancel(cancel);
        if (stopping is not null) { try { await stopping.ConfigureAwait(false); } catch { /* it stopped */ } }
        try { _folder.Delete(record); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { _log($"downloads: couldn't delete {record.Folder}", error); }
        ListChanged?.Invoke();
    }

    /// <summary>Stops everything and removes every download.</summary>
    public async Task DeleteAllAsync()
    {
        await DeleteManyAsync(Items).ConfigureAwait(false);
        lock (_gate) _finishedInBatch.Clear();
    }

    /// <summary>
    /// Deletes several. The waiting ones go first and the one downloading last, so the queue
    /// doesn't start (and contact a server for) each next one only to have it deleted too.
    /// </summary>
    public async Task DeleteManyAsync(IEnumerable<DownloadRecord> records)
    {
        foreach (var record in RunningLast(records)) await DeleteAsync(record).ConfigureAwait(false);
    }

    /// <summary>Pauses several, the one downloading last (see <see cref="DeleteManyAsync"/>).</summary>
    public void PauseMany(IEnumerable<DownloadRecord> records)
    {
        foreach (var record in RunningLast(records)) Pause(record);
    }

    private List<DownloadRecord> RunningLast(IEnumerable<DownloadRecord> records)
    {
        string? running;
        lock (_gate) running = _running?.Folder;
        return [.. records.OrderBy(r => r.Folder == running)];
    }

    /// <summary>
    /// Removes finished downloads of episodes and chapters that have been marked watched (or read)
    /// for at least <paramref name="after"/>. The first time one is seen watched, the time is
    /// noted; it goes on a later run. Returns how many were removed.
    /// </summary>
    public async Task<int> CleanUpWatchedAsync(Func<DownloadRecord, Task<bool>> isWatched, TimeSpan after, DateTimeOffset now)
    {
        var removed = 0;
        foreach (var copy in Items.Where(r => r.IsDone))
        {
            var watched = await isWatched(copy).ConfigureAwait(false);
            DownloadRecord? record;
            var remove = false;
            lock (_gate)
            {
                record = _items.FirstOrDefault(r => r.Folder == copy.Folder);
                if (record is null) continue;
                if (!watched) { if (record.WatchedSince is not null) { record.WatchedSince = null; Save(record); } continue; }
                if (record.WatchedSince is null) { record.WatchedSince = now; Save(record); }
                else remove = now - record.WatchedSince.Value >= after;
            }
            if (remove) { await DeleteAsync(record).ConfigureAwait(false); removed++; }
        }
        return removed;
    }

    /// <summary>
    /// The player ticks an episode the moment it starts (as the website does), so the one you're
    /// on only counts once it was played to the end: progress back at 0, or past 85%. The reader
    /// ticks a chapter only at its last page.
    /// </summary>
    public static bool IsFinished(LibraryEntry entry, int number, bool chapter)
    {
        if (!entry.WatchedEpisodes.Contains(number)) return false;
        if (chapter || entry.Episode != number) return true;
        return entry.Duration > 0 && (entry.Time == 0 || entry.Time > entry.Duration * 0.85);
    }

    private void Control(DownloadRecord which, Action<DownloadRecord> change)
    {
        DownloadRecord? record;
        CancellationTokenSource? cancel = null;
        lock (_gate)
        {
            record = _items.FirstOrDefault(r => r.Folder == which.Folder);
            if (record is null) return;
            change(record);
            if (_running == record && record.State != DownloadState.Downloading) cancel = _runningCts;
            Save(record);
        }
        TryCancel(cancel);
        Changed?.Invoke(Copy(record));
        _wake.Release();
    }

    private static void TryCancel(CancellationTokenSource? cancel)
    {
        try { cancel?.Cancel(); }
        catch (ObjectDisposedException) { /* that download already ended */ }
    }

    /// <summary>Completes when nothing is queued or downloading (for tests).</summary>
    public async Task IdleAsync(CancellationToken ct = default)
    {
        while (true)
        {
            lock (_gate) if (_running is null && !_items.Any(r => r.State == DownloadState.Queued)) return;
            await Task.Delay(10, ct).ConfigureAwait(false);
        }
    }

    // ---------- the queue ----------

    private async Task WorkAsync()
    {
        while (true)
        {
            try
            {
                DownloadRecord? next;
                CancellationTokenSource? cts = null;
                Task? task = null;
                // Picked and marked in one step, so a delete can't slip in between.
                lock (_gate)
                {
                    next = _items.Where(r => r.State == DownloadState.Queued).OrderBy(r => r.Added).FirstOrDefault();
                    if (next is not null)
                    {
                        cts = new CancellationTokenSource();
                        next.State = DownloadState.Downloading;
                        next.Error = null;
                        _running = next;
                        _runningCts = cts;
                        Save(next);
                        task = RunAsync(next, cts.Token);
                        _runningTask = task;
                    }
                }
                if (next is null)
                {
                    List<DownloadRecord> finished;
                    lock (_gate) { finished = [.. _finishedInBatch]; _finishedInBatch.Clear(); }
                    if (finished.Count > 0) BatchFinished?.Invoke(finished);
                    Idle?.Invoke();
                    await _wake.WaitAsync().ConfigureAwait(false);
                    continue;
                }
                Changed?.Invoke(Copy(next));
                await task!.ConfigureAwait(false);
                lock (_gate) { _running = null; _runningCts = null; _runningTask = null; }
                cts!.Dispose();
            }
            catch (Exception error)
            {
                _log("downloads: the queue hit a problem", error);
                lock (_gate) { _running = null; _runningCts = null; _runningTask = null; }
                await Task.Delay(1000).ConfigureAwait(false);
            }
        }
    }

    private async Task RunAsync(DownloadRecord record, CancellationToken ct)
    {
        await Task.Yield(); // started under the lock: the work itself runs after it's released
        DownloadRecord work;
        lock (_gate) work = record.Copy();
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
            var needed = work.Kind == DownloadKind.Episode ? EpisodeFreeSpace : ChapterFreeSpace;
            if (FreeSpace() is { } free && free < needed)
                throw new PlaybackException($"There's less than {(needed >= 1L << 30 ? $"{needed >> 30} GB" : $"{needed >> 20} MB")} free on this drive.");
            if (work.Kind == DownloadKind.Episode)
            {
                var stream = await _episodeStream(work, ct).ConfigureAwait(false);
                if (stream.Embed is not null) throw new PlaybackException("This episode can't be downloaded.");
                await _episodes.RunAsync(stream, work, progress, ct).ConfigureAwait(false);
            }
            else await _chapters.RunAsync((fresh, token) => _chapterPages(work, fresh, token), work, progress, ct).ConfigureAwait(false);
            lock (_gate)
            {
                CopyResults(work, record);
                record.State = DownloadState.Done;
                record.Finished = DateTimeOffset.UtcNow;
                if (_items.Contains(record)) { Save(record); _finishedInBatch.Add(record.Copy()); }
            }
            _log($"downloads: {record.Site} {record.TitleId} {record.Kind} {record.Number} done ({record.Bytes >> 20} MB)", null);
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
            _log($"downloads: {record.Site} {record.TitleId} {record.Kind} {record.Number} failed", error);
            lock (_gate)
            {
                record.State = DownloadState.Failed;
                record.Error = message;
                if (_items.Contains(record)) Save(record);
            }
        }
        Changed?.Invoke(Copy(record));
    }

    private long? FreeSpace()
    {
        try { return new DriveInfo(Path.GetPathRoot(_folder.Root)!).AvailableFreeSpace; }
        catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException) { return null; }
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
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { _log($"downloads: couldn't save {record.Folder}", error); }
    }

    /// <summary>Reports straight away on the thread that reports (System.Progress posts to a context).</summary>
    private sealed class Progress(Action<DownloadProgress> report) : IProgress<DownloadProgress>
    {
        public void Report(DownloadProgress value) => report(value);
    }
}
