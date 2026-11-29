#if WINDOWS
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Maui.Controls;
using Microsoft.UI.Windowing;
using WinRT.Interop;

namespace SecureChat.App.Services;

public static partial class TrayService
{
    private const uint NIM_ADD = 0;
    private const uint NIM_MODIFY = 1;
    private const uint NIM_DELETE = 2;
    private const uint NIF_MESSAGE = 0x1;
    private const uint NIF_ICON = 0x2;
    private const uint NIF_TIP = 0x4;
    private const uint WM_TRAY = 0x0400 + 1;
    private const uint WM_RBUTTONUP = 0x0205;
    private const uint WM_LBUTTONDBLCLK = 0x0203;
    private const uint TPM_RETURNCMD = 0x0100;
    private const int IDI_APPLICATION = 32516;

    private static Window? _window;
    private static Action? _show;
    private static Action? _exit;
    private static IntPtr _hwnd;
    private static IntPtr _icon;
    private static IntPtr _badgeIcon;
    private static bool _iconOwned;
    private static bool _exiting;
    private static bool _added;
    private static readonly WndProcDelegate WndProcHandler = OnTrayWindowMessage;

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASS
    {
        public uint style;
        public WndProcDelegate lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassW(ref WNDCLASS lpWndClass);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(
        uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle,
        int x, int y, int nWidth, int nHeight, IntPtr hWndParent,
        IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT pt);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenuW(IntPtr hMenu, uint flags, uint id, string text);

    [DllImport("user32.dll")]
    private static extern uint TrackPopupMenu(
        IntPtr hMenu, uint flags, int x, int y, int reserved, IntPtr hWnd, IntPtr lpRect);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr hMenu);

    [DllImport("user32.dll")]
    private static extern IntPtr LoadIconW(IntPtr hInstance, IntPtr lpIconName);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr ExtractIconW(IntPtr hInstance, string exeFileName, int iconIndex);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIconW(uint message, ref NOTIFYICONDATA data);

    static partial void AttachCore(Window window, Action onShow, Action onExit)
    {
        if (_added) return;
        _window = window;
        _show = onShow;
        _exit = onExit;
        _exiting = false;

        try
        {
            var cls = new WNDCLASS
            {
                lpfnWndProc = WndProcHandler,
                hInstance = Process.GetCurrentProcess().Handle,
                lpszClassName = "SecureChatTrayWindow"
            };
            RegisterClassW(ref cls);
            _hwnd = CreateWindowExW(0, cls.lpszClassName, "SecureChat Tray", 0,
                0, 0, 0, 0, new IntPtr(-3), IntPtr.Zero, cls.hInstance, IntPtr.Zero);
            try
            {
                var exePath = Process.GetCurrentProcess().MainModule?.FileName ?? string.Empty;
                _icon = ExtractIconW(Process.GetCurrentProcess().Handle, exePath, 0);
                _iconOwned = _icon != IntPtr.Zero;
            }
            catch { }
            if (_icon == IntPtr.Zero)
                _icon = LoadIconW(IntPtr.Zero, new IntPtr(IDI_APPLICATION));

            var data = new NOTIFYICONDATA
            {
                cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
                hWnd = _hwnd,
                uID = 1,
                uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
                uCallbackMessage = WM_TRAY,
                hIcon = _icon,
                szTip = "SecureChat"
            };
            _added = Shell_NotifyIconW(NIM_ADD, ref data);

            if (window.Handler?.PlatformView is not Microsoft.Maui.MauiWinUIWindow native)
                return;
            native.AppWindow.Closing += (_, args) =>
            {
                if (_exiting) return;
                args.Cancel = true;
                HideWindow();
            };
        }
        catch { }
    }

    static partial void UpdateCore(int unread)
    {
        if (!_added) return;
        try
        {
            var data = new NOTIFYICONDATA
            {
                cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
                hWnd = _hwnd,
                uID = 1,
                uFlags = NIF_ICON | NIF_TIP,
                hIcon = IconForUnread(unread),
                szTip = unread > 0 ? $"SecureChat ({unread})" : "SecureChat"
            };
            Shell_NotifyIconW(NIM_MODIFY, ref data);
        }
        catch { }
    }

    private static IntPtr IconForUnread(int unread)
    {
        if (unread <= 0 || _icon == IntPtr.Zero)
        {
            ClearBadge();
            return _icon;
        }

        try
        {
            using var baseIcon = System.Drawing.Icon.FromHandle(_icon);
            using var bitmap = baseIcon.ToBitmap();
            using var graphics = System.Drawing.Graphics.FromImage(bitmap);
            var size = Math.Max(10, bitmap.Width / 4);
            graphics.FillEllipse(
                System.Drawing.Brushes.Red,
                bitmap.Width - size - 1, 0, size, size);

            var handle = bitmap.GetHicon();
            if (_badgeIcon != IntPtr.Zero && _badgeIcon != handle)
                DestroyIcon(_badgeIcon);
            _badgeIcon = handle;
            return _badgeIcon;
        }
        catch
        {
            return _icon;
        }
    }

    private static void ClearBadge()
    {
        if (_badgeIcon == IntPtr.Zero) return;
        DestroyIcon(_badgeIcon);
        _badgeIcon = IntPtr.Zero;
    }

    static partial void FinishCore()
    {
        _exiting = true;
        try
        {
            if (_added)
            {
                var data = new NOTIFYICONDATA
                {
                    cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
                    hWnd = _hwnd,
                    uID = 1
                };
                Shell_NotifyIconW(NIM_DELETE, ref data);
                _added = false;
            }
            if (_hwnd != IntPtr.Zero) DestroyWindow(_hwnd);
            ClearBadge();
            if (_iconOwned && _icon != IntPtr.Zero)
            {
                DestroyIcon(_icon);
                _iconOwned = false;
            }
        }
        catch { }
    }

    private static void HideWindow()
    {
        if (_window?.Handler?.PlatformView is not Microsoft.Maui.MauiWinUIWindow native)
            return;
        try { native.AppWindow.Hide(); }
        catch { }
    }

    private static void ShowWindow()
    {
        if (_window?.Handler?.PlatformView is not Microsoft.Maui.MauiWinUIWindow native)
            return;
        try
        {
            native.AppWindow.Show();
            if (native.AppWindow.Presenter is OverlappedPresenter presenter)
                presenter.Restore();
            native.Activate();
        }
        catch { }
    }

    private static IntPtr OnTrayWindowMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WM_TRAY)
        {
            var low = (uint)(lParam.ToInt64() & 0xFFFF);
            if (low == WM_LBUTTONDBLCLK)
            {
                _show?.Invoke();
            }
            else if (low == WM_RBUTTONUP)
            {
                var menu = CreatePopupMenu();
                if (menu != IntPtr.Zero)
                {
                    var session = AppServices.Get<AppSession>();
                    AppendMenuW(menu, 0, 1, Loc.T("tray_open", "Open SecureChat"));
                    var notifyText = session.NotificationsEnabled
                        ? Loc.T("tray_disable", "Disable notifications")
                        : Loc.T("tray_enable", "Enable notifications");
                    AppendMenuW(menu, session.NotificationsEnabled ? 0x8u : 0u, 3, notifyText);
                    AppendMenuW(menu, 0, 2, Loc.T("tray_exit", "Exit SecureChat"));
                    SetForegroundWindow(hWnd);
                    GetCursorPos(out var pt);
                    var cmd = TrackPopupMenu(menu, TPM_RETURNCMD, pt.X, pt.Y, 0, hWnd, IntPtr.Zero);
                    DestroyMenu(menu);
                    if (cmd == 1) _show?.Invoke();
                    else if (cmd == 3)
                    {
                        var current = AppServices.Get<AppSession>();
                        current.NotificationsEnabled = !current.NotificationsEnabled;
                        _ = SecureChat.App.App.SaveAppearanceAsync();
                    }
                    else if (cmd == 2)
                    {
                        FinishCore();
                        _exit?.Invoke();
                    }
                }
            }
            return IntPtr.Zero;
        }
        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }
}
#endif
