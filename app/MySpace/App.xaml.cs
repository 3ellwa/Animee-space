using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using Microsoft.Windows.AppNotifications;
using MySpace.Services;

namespace MySpace;

public partial class App : Application
{
    private MainWindow? _window;

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) => Log.Error("unhandled UI exception", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("unhandled exception", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => Log.Error("unobserved task exception", e.Exception);
    }

    public static MainWindow? MainWindow { get; private set; }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        // The window shows at once; services (database, clients) come up right behind it.
        // Started by Windows at sign-in, it stays hidden in the tray until opened.
        _window = new MainWindow();
        MainWindow = _window;
        var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
        var fromNotification = activation.Kind == ExtendedActivationKind.AppNotification;
        if (!Program.StartedInBackground || fromNotification) _window.Activate();
        Log.Info($"start {AppInfo.Version}{(Program.StartedInBackground ? " (in the tray)" : "")}");
        try
        {
            await AppServices.InitializeAsync();
        }
        catch (Exception error)
        {
            Log.Error("start-up failed", error);
            throw;
        }
        _window.ShowStart();
        _ = Task.Run(Log.PruneOldFiles);
        StartWithWindows.RepairPath();
        AppServices.Get<EpisodeAlerts>().Start();
        var updates = AppServices.Get<Updates>();
        updates.Ready += version => EpisodeAlerts.ShowUpdateReady(version);
        AppServices.Get<Core.Downloads.DownloadManager>().BatchFinished += EpisodeAlerts.ShowDownloadsFinished;
        AppServices.Get<DownloadCleanup>().Start();
        updates.Start();
        if (fromNotification && activation.Data is AppNotificationActivatedEventArgs clicked)
            EpisodeAlerts.Open(clicked.Arguments);
    }

    /// <summary>
    /// The app was started again while running (Start menu, sign-in start, a notification): the
    /// second copy handed over to this one. Runs on a background thread.
    /// </summary>
    public static void OnActivatedAgain(AppActivationArguments args)
    {
        Ui.Post(() =>
        {
            if (args.Kind == ExtendedActivationKind.AppNotification && args.Data is AppNotificationActivatedEventArgs clicked)
                EpisodeAlerts.Open(clicked.Arguments);
            else if (args.Kind == ExtendedActivationKind.Launch && IsBackgroundStart(args))
                return; // sign-in start while already running: nothing to show
            else
                ShowWindow();
        });
    }

    private static bool IsBackgroundStart(AppActivationArguments args)
        => args.Data is Windows.ApplicationModel.Activation.ILaunchActivatedEventArgs launch
           && (launch.Arguments ?? "").Contains(StartWithWindows.BackgroundArgument, StringComparison.Ordinal);

    /// <summary>Brings the window back (from the tray, or from behind other windows).</summary>
    public static void ShowWindow() => MainWindow?.ShowFromTray();
}
