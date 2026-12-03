using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using Microsoft.Windows.AppNotifications;
using MySpace.Services;
using Velopack;

namespace MySpace;

/// <summary>
/// One copy of the app at a time: starting it again (from the Start menu, Windows start-up or a
/// notification) brings the running copy forward instead, so two copies never share the database.
/// </summary>
public static class Program
{
    private const string InstanceKey = "my-space-main";

    /// <summary>Windows accepted the app's notification registration.</summary>
    public static bool NotificationsRegistered { get; private set; }

    /// <summary>Started by Windows at sign-in: stay in the tray, don't open the window.</summary>
    public static bool StartedInBackground { get; private set; }

    [STAThread]
    private static int Main(string[] args)
    {
        // Installer and updater hooks first: on install, update or uninstall Velopack runs the app
        // briefly with special arguments and this returns only for a normal start.
        VelopackApp.Build()
            .OnBeforeUninstallFastCallback(_ => Updates.CleanUpBeforeUninstall())
            .Run();

        WinRT.ComWrappersSupport.InitializeComWrappers();
        StartedInBackground = args.Contains(StartWithWindows.BackgroundArgument);

        // Notifications register first thing, as the Windows App SDK requires, so a click on one
        // that starts the app arrives as this start's arguments. Clicks while running come here.
        try
        {
            AppNotificationManager.Default.NotificationInvoked += (_, e) => Ui.Post(() => EpisodeAlerts.Open(e.Arguments));
            // Name and icon given here, or Windows shows the exe's file name ("MySpace").
            AppNotificationManager.Default.Register(AppInfo.Name, new Uri(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico")));
            NotificationsRegistered = true;
        }
        catch (Exception error)
        {
            Log.Error("notifications: Windows refused to register this app", error);
        }

        var instance = AppInstance.FindOrRegisterForKey(InstanceKey);
        if (!instance.IsCurrent)
        {
            Redirect(instance, AppInstance.GetCurrent().GetActivatedEventArgs());
            return 0;
        }
        instance.Activated += (_, e) => App.OnActivatedAgain(e);

        Application.Start(p =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new App();
        });
        return 0;
    }

    /// <summary>
    /// Hands this start to the running copy. The wait keeps COM calls flowing on this STA thread,
    /// as the Windows App SDK sample does (a plain Wait could deadlock).
    /// </summary>
    private static void Redirect(AppInstance target, AppActivationArguments args)
    {
        var done = CreateEvent(IntPtr.Zero, true, false, null);
        _ = Task.Run(async () =>
        {
            try { await target.RedirectActivationToAsync(args); }
            finally { SetEvent(done); }
        });
        _ = CoWaitForMultipleObjects(CwmoDefault, Infinite, 1, [done], out _);
        CloseHandle(done);
    }

    private const uint CwmoDefault = 0, Infinite = 0xFFFFFFFF;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateEvent(IntPtr attributes, bool manualReset, bool initialState, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetEvent(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("ole32.dll")]
    private static extern uint CoWaitForMultipleObjects(uint flags, uint timeout, int count, IntPtr[] handles, out uint index);
}
