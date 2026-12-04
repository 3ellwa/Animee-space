using System.Net;
using Microsoft.Extensions.DependencyInjection;
using MySpace.Core.Account;
using MySpace.Core.Api;
using MySpace.Core.Library;
using MySpace.Core.Playback;
using MySpace.Core.Data;
using MySpace.Core.Downloads;
using MySpace.Core.Search;
using MySpace.Core.Sites;

namespace MySpace.Services;

/// <summary>Builds the app's services once at start-up. Everything long-lived is a singleton.</summary>
public static class AppServices
{
    public static IServiceProvider Provider { get; private set; } = null!;

    /// <summary>True once InitializeAsync has built the services (pages can show before that).</summary>
    public static bool IsReady => Provider is not null;

    public static T Get<T>() where T : notnull => Provider.GetRequiredService<T>();

    /// <summary>%LOCALAPPDATA%\MySpace: database, logs. Never the install folder (updates replace it).</summary>
    public static string DataFolder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MySpace");

    /// <summary>The server episodes are downloaded from unless the one playing is also in <see cref="DownloadSources"/>.</summary>
    public const string DownloadEpisodeSource = "kickassanime";

    /// <summary>Servers episodes can be downloaded from: Sora (Japanese + English) and Noor (Arabic subtitles).</summary>
    /// <summary>The server whose episodes get Sora's subtitles added (it has only Arabic).</summary>
    public const string BorrowsSubtitles = "anime4up";

    public static readonly IReadOnlySet<string> DownloadSources = new HashSet<string> { "kickassanime", "anime4up" };

    /// <summary>Downloaded episodes and chapters. Kept when the app is uninstalled, like the library.</summary>
    public static string DownloadsFolder { get; } = Path.Combine(DataFolder, "downloads");

    public static async Task InitializeAsync()
    {
        var db = await AppDatabase.OpenAsync(Path.Combine(DataFolder, "myspace.db"));
        var services = new ServiceCollection();
        services.AddSingleton(db);
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(sp => new ResponseCache(db, sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton(_ => CreateHttpClient());
        services.AddSingleton(sp => new SiteClients(SiteInfo.All
            .Select(site => new SiteApiClient(site, sp.GetRequiredService<HttpClient>(), sp.GetRequiredService<ResponseCache>()))
            .ToArray()));
        services.AddSingleton(sp => new GlobalSearch(sp.GetRequiredService<SiteClients>().All));
        services.AddSingleton(sp => new LibraryStore(db, sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton(sp => new AccountClient(sp.GetRequiredService<HttpClient>()));
        services.AddSingleton<ISessionTokenStore, CredentialTokenStore>();
        // Native playback sources, tried in this order; video goes straight from them to this PC.
        services.AddSingleton<IMatchCache>(sp => new StoreMatchCache(sp.GetRequiredService<LibraryStore>()));
        services.AddSingleton(sp => new AniListIds(sp.GetRequiredService<HttpClient>(), sp.GetRequiredService<IMatchCache>()));
        services.AddSingleton(sp => new PlaybackSources(
            animee: new IEpisodeSource[]
        {
            new KickAssAnimeSource(sp.GetRequiredService<HttpClient>(), sp.GetRequiredService<IMatchCache>()),
            new AnimeParadiseSource(sp.GetRequiredService<HttpClient>(), sp.GetRequiredService<IMatchCache>()),
            // Noor: Anime4up's own servers, Japanese with Arabic subtitles, plain HLS.
            new Anime4upSource(sp.GetRequiredService<HttpClient>(), sp.GetRequiredService<IMatchCache>()),
            // 3ellwa plays in its own web player (see PlayerPage.Embed), used when the native ones can't.
            // The website's other web players aren't here: Rem showed scam ads over the episode (Dec 2,
            // 2026) and the rest refuse to run sandboxed, so they can't be kept ad-free.
            new AniEmbedSource(sp.GetRequiredService<HttpClient>(), sp.GetRequiredService<AniListIds>()),
        },
            // cinemee: its own servers' web players, as the site resolves them.
            cinemee: SiteEmbedSource.Cinemee(sp.GetRequiredService<SiteClients>()[Site.Cinemee]),
            downloaded: new DownloadedSource(sp.GetRequiredService<DownloadFolder>(), Site.Animee)));
        services.AddSingleton(_ => new DownloadFolder(DownloadsFolder));
        services.AddSingleton(sp => new SubtitleBorrower(sp.GetRequiredService<HttpClient>(), Path.Combine(DataFolder, "borrowed-subtitles")));
        services.AddSingleton(sp =>
        {
            var http = CreateDownloadClient();
            var sources = sp.GetRequiredService<PlaybackSources>();
            var sites = sp.GetRequiredService<SiteClients>();
            return new DownloadManager(sp.GetRequiredService<DownloadFolder>(), new EpisodeDownloader(http), new ChapterDownloader(http),
                episodeStream: async (record, ct) =>
                {
                    // Episodes are downloaded only from the servers that send plain video (no web player).
                    var source = sources.For(Site.Animee).FirstOrDefault(s => s.Id == record.SourceId && DownloadSources.Contains(s.Id))
                        ?? throw new PlaybackException("Episodes can't be downloaded from this server.");
                    var match = record.Match?.ToAnimeTitle() ?? throw new PlaybackException("This download is missing its title details. Delete it and download again.");
                    var stream = await source.GetStreamAsync(match, record.Number, dub: false, ct);
                    // Noor has only Arabic: Sora's subtitles for the episode are saved with it too.
                    if (source.Id == BorrowsSubtitles && sources.For(Site.Animee).FirstOrDefault(s => s.Id == DownloadEpisodeSource) is { } sora)
                    {
                        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        limit.CancelAfter(TimeSpan.FromSeconds(45));
                        try
                        {
                            var borrowed = await sp.GetRequiredService<SubtitleBorrower>().BorrowAsync(sora, match, record.Number, stream, limit.Token);
                            if (borrowed.Count > 0) stream = stream with { Subtitles = [.. stream.Subtitles, .. borrowed] };
                        }
                        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { Log.Warn("downloads: borrowing subtitles took too long; saving without them"); }
                        catch (IOException error) { Log.Warn("downloads: borrowed subtitles not saved", error); }
                    }
                    return stream;
                },
                chapterPages: async (record, fresh, ct) =>
                    (await sites[Site.Mangee].GetChapterPagesAsync($"{record.TitleId}:{record.Number}", record.FullQuality, fresh, ct)).Value.Pages,
                log: (message, error) => { if (error is null) Log.Info(message); else Log.Warn(message, error); });
        });
        services.AddSingleton(sp => new LibraryService(sp.GetRequiredService<LibraryStore>(), sp.GetRequiredService<SiteClients>()));
        services.AddSingleton(sp => new AccountService(
            sp.GetRequiredService<AccountClient>(), sp.GetRequiredService<ISessionTokenStore>(),
            sp.GetRequiredService<LibraryStore>(), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton(sp => new PlayerSettings(sp.GetRequiredService<LibraryStore>(), sp.GetRequiredService<AccountService>()));
        services.AddSingleton(sp => new DesktopSettings(sp.GetRequiredService<LibraryStore>()));
        services.AddSingleton(sp => new Presence(sp.GetRequiredService<DesktopSettings>(), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton(_ => new Updates());
        services.AddSingleton(sp => new EpisodeAlerts(sp.GetRequiredService<DesktopSettings>(), sp.GetRequiredService<LibraryStore>(), sp.GetRequiredService<SiteClients>()));
        services.AddSingleton(sp => new DownloadCleanup(sp.GetRequiredService<DownloadManager>(), sp.GetRequiredService<DesktopSettings>(), sp.GetRequiredService<LibraryStore>()));
        Provider = services.BuildServiceProvider();
        await Get<DesktopSettings>().LoadAsync();
        _ = Task.Run(() => Get<SubtitleBorrower>().Clean(TimeSpan.FromDays(2)));

        // Downloads interrupted when the app last closed carry on (read from disk off the UI thread).
        var downloads = Get<DownloadManager>();
        _ = Task.Run(() =>
        {
            try { downloads.Start(); }
            catch (Exception error) { Log.Error("downloads didn't start", error); }
        });

        // The saved session is checked in the background; the library works meanwhile.
        var account = Get<AccountService>();
        account.StateChanged += () =>
        {
            if (account.LastSyncError is { } error) Log.Warn($"sync: {error}");
        };
        _ = Task.Run(async () =>
        {
            try { await account.RestoreAsync(); }
            catch (Exception error) { Log.Error("restoring the session failed", error); }
        });

        // Old cached answers are removed in the background; start-up never waits for it.
        _ = Task.Run(async () =>
        {
            try { await Get<ResponseCache>().PruneAsync(); }
            catch (Exception error) { Log.Warn("cache prune failed", error); }
        });
    }

    /// <summary>
    /// For downloads: no overall time limit (a 1080p piece on a slow line takes a while); the
    /// downloaders give up on a piece only when nothing arrives for a while.
    /// </summary>
    private static HttpClient CreateDownloadClient()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            ConnectTimeout = TimeSpan.FromSeconds(15),
            UseCookies = false,
        };
        var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"MySpace/{AppInfo.Version} (Windows)");
        return http;
    }

    private static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            ConnectTimeout = TimeSpan.FromSeconds(10),
            // The catalogue needs no cookies; account requests add the session explicitly.
            UseCookies = false,
        };
        var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"MySpace/{AppInfo.Version} (Windows)");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        return http;
    }
}

/// <summary>The three site clients, by site.</summary>
public sealed class SiteClients(IReadOnlyList<SiteApiClient> all)
{
    public IReadOnlyList<SiteApiClient> All { get; } = all;
    public SiteApiClient this[Site site] => All.First(c => c.Site.Site == site);
}
