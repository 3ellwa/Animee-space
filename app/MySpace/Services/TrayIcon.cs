using System.Runtime.InteropServices;

namespace MySpace.Services;

/// <summary>
/// The notification-area icon (WinUI has none of its own): click to open the window, right-click
/// for Open / Quit. Its messages arrive on the main window, which keeps receiving them while
/// hidden. The icon comes back by itself if Explorer restarts.
/// </summary>
public sealed partial class TrayIcon : IDisposable
{
    private const uint CallbackMessage = 0x8000 + 0x101; // WM_APP + n
    private const uint IconId = 1;
    private const int OpenCommand = 1, QuitCommand = 2;

    private readonly IntPtr _window;
    private readonly Action _open;
    private readonly Action _quit;
    private readonly SubclassProc _proc; // kept alive while subclassed
    private readonly uint _taskbarCreated;
    private IntPtr _icon;
    private bool _shown;
    private bool _disposed;

    public TrayIcon(IntPtr window, string iconPath, Action open, Action quit)
    {
        _window = window;
        _open = open;
        _quit = quit;
        _icon = LoadImage(IntPtr.Zero, iconPath, ImageIcon, GetSystemMetrics(SmCxSmIcon), GetSystemMetrics(SmCySmIcon), LrLoadFromFile);
        if (_icon == IntPtr.Zero) Log.Warn($"tray: couldn't load the icon ({Marshal.GetLastWin32Error()})");
        _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
        _proc = OnMessage;
        if (!SetWindowSubclass(_window, _proc, 1, IntPtr.Zero))
            Log.Warn("tray: couldn't listen to the window's messages");
    }

    public bool IsShown => _shown;

    public void Show()
    {
        if (_shown || _disposed) return;
        var data = Data(NifMessage | NifIcon | NifTip);
        if (Shell_NotifyIcon(NimAdd, ref data)) _shown = true;
        else Log.Warn("tray: Windows didn't add the icon");
    }

    public void Hide()
    {
        if (!_shown) return;
        var data = Data(0);
        Shell_NotifyIcon(NimDelete, ref data);
        _shown = false;
    }

    private NotifyIconData Data(uint flags) => new()
    {
        cbSize = (uint)Marshal.SizeOf<NotifyIconData>(),
        hWnd = _window,
        uID = IconId,
        uFlags = flags,
        uCallbackMessage = CallbackMessage,
        hIcon = _icon,
        szTip = AppInfo.Name,
    };

    private IntPtr OnMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, IntPtr refData)
    {
        if (msg == CallbackMessage && (uint)wParam == IconId)
        {
            switch ((uint)lParam.ToInt64() & 0xFFFF)
            {
                case WmLButtonUp:
                    _open();
                    break;
                case WmRButtonUp:
                    ShowMenu();
                    break;
            }
            return IntPtr.Zero;
        }
        if (msg == _taskbarCreated && _shown)
        {
            // Explorer restarted and forgot the icon.
            _shown = false;
            Show();
        }
        return DefSubclassProc(hwnd, msg, wParam, lParam);
    }

    private void ShowMenu()
    {
        var menu = CreatePopupMenu();
        try
        {
            AppendMenu(menu, MfString, OpenCommand, $"Open {AppInfo.Name}");
            AppendMenu(menu, MfSeparator, 0, null);
            AppendMenu(menu, MfString, QuitCommand, "Quit");
            GetCursorPos(out var point);
            // Without this the menu doesn't close when clicking elsewhere.
            SetForegroundWindow(_window);
            var command = TrackPopupMenu(menu, TpmReturnCmd | TpmRightButton | TpmBottomAlign, point.X, point.Y, 0, _window, IntPtr.Zero);
            if (command == OpenCommand) _open();
            else if (command == QuitCommand) _quit();
        }
        finally { DestroyMenu(menu); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Hide();
        RemoveWindowSubclass(_window, _proc, 1);
        if (_icon != IntPtr.Zero) { DestroyIcon(_icon); _icon = IntPtr.Zero; }
    }

    // ---------- Win32 ----------

    private const uint NimAdd = 0, NimDelete = 2;
    private const uint NifMessage = 1, NifIcon = 2, NifTip = 4;
    private const uint WmLButtonUp = 0x0202, WmRButtonUp = 0x0205;
    private const uint MfString = 0, MfSeparator = 0x800;
    private const uint TpmReturnCmd = 0x100, TpmRightButton = 2, TpmBottomAlign = 0x20;
    private const uint ImageIcon = 1, LrLoadFromFile = 0x10;
    private const int SmCxSmIcon = 49, SmCySmIcon = 50;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X; public int Y; }

    private delegate IntPtr SubclassProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, IntPtr refData);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint message, ref NotifyIconData data);

    [DllImport("comctl32.dll")]
    private static extern bool SetWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id, IntPtr refData);

    [DllImport("comctl32.dll")]
    private static extern bool RemoveWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string name);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadImage(IntPtr instance, string name, uint type, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenu(IntPtr menu, uint flags, nuint id, string? text);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr menu);

    [DllImport("user32.dll")]
    private static extern int TrackPopupMenu(IntPtr menu, uint flags, int x, int y, int reserved, IntPtr hwnd, IntPtr rect);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Point point);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);
}
