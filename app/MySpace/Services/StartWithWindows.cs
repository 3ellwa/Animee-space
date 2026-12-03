using Microsoft.Win32;

namespace MySpace.Services;

/// <summary>
/// "Start with Windows": a value under HKCU\...\Run that starts the app in the tray at sign-in.
/// The registry is the setting (no copy elsewhere), so turning it off in Task Manager's Startup
/// apps shows as off here too.
/// </summary>
public static class StartWithWindows
{
    public const string BackgroundArgument = "--background";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "MySpace";

    private static string Command => $"\"{Environment.ProcessPath}\" {BackgroundArgument}";

    public static bool IsOn
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string;
        }
    }

    public static void Set(bool on)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
        if (on) key.SetValue(ValueName, Command);
        else key.DeleteValue(ValueName, throwOnMissingValue: false);
    }

    /// <summary>After an update or a move the exe path changes: point the entry at this copy.</summary>
    public static void RepairPath()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key?.GetValue(ValueName) is string current && !string.Equals(current, Command, StringComparison.OrdinalIgnoreCase))
            {
                key.SetValue(ValueName, Command);
                Log.Info("start with Windows: updated the start-up entry to this copy");
            }
        }
        catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            Log.Warn("start with Windows: couldn't update the start-up entry", error);
        }
    }
}
