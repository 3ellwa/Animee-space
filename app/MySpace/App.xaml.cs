using Microsoft.UI.Xaml;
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
        _window = new MainWindow();
        MainWindow = _window;
        _window.Activate();
        Log.Info($"start {AppInfo.Version}");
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
    }
}
