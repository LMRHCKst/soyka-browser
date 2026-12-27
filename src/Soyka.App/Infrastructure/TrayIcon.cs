using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Soyka.Infrastructure;

/// <summary>
/// Значок в системном трее через Shell_NotifyIcon (без WinForms).
/// Левая кнопка/двойной клик — показать окно, правая — меню «Показать / Новая вкладка / Выход».
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private const int WmApp = 0x8000;
    private const int WmTray = WmApp + 0x51;
    private const int WmContextMenu = 0x007B;
    private const int WmLButtonUp = 0x0202;
    private const int WmLButtonDblClk = 0x0203;
    private const int WmRButtonUp = 0x0205;

    private const uint NimAdd = 0x00000000;
    private const uint NimModify = 0x00000001;
    private const uint NimDelete = 0x00000002;

    private const uint NifMessage = 0x00000001;
    private const uint NifIcon = 0x00000002;
    private const uint NifTip = 0x00000004;

    private const uint MfString = 0x00000000;
    private const uint MfSeparator = 0x00000800;
    private const uint TpmRightButton = 0x0002;
    private const uint TpmBottomAlign = 0x0020;
    private const uint TpmNonotify = 0x0080;

    private readonly IntPtr _hwnd;
    private readonly HwndSource? _source;
    private readonly Action _onShow;
    private readonly Action _onNewTab;
    private readonly Action _onExit;
    private readonly Icon? _icon;
    private readonly uint _taskbarCreated;
    private bool _added;
    private bool _disposed;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public int cbSize;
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
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATAW lpData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessageW(string lpString);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenuW(IntPtr hMenu, uint uFlags, UIntPtr uIDNewItem, string? lpNewItem);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr hMenu);

    [DllImport("user32.dll")]
    private static extern uint TrackPopupMenuEx(IntPtr hMenu, uint uFlags, int x, int y, IntPtr hWnd, IntPtr lptpm);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    public bool IconAdded => _added;

    public TrayIcon(Window window, Action onShow, Action onNewTab, Action onExit)
    {
        _onShow = onShow;
        _onNewTab = onNewTab;
        _onExit = onExit;
        _hwnd = new WindowInteropHelper(window).Handle;
        _source = HwndSource.FromHwnd(_hwnd);
        _source?.AddHook(WndProc);
        _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");

        try
        {
            _icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        }
        catch
        {
            _icon = null;
        }

        AddIcon();
    }

    private NOTIFYICONDATAW BuildData()
    {
        return new NOTIFYICONDATAW
        {
            cbSize = Marshal.SizeOf<NOTIFYICONDATAW>(),
            hWnd = _hwnd,
            uID = 1,
            uFlags = NifMessage | NifIcon | NifTip,
            uCallbackMessage = WmTray,
            hIcon = _icon?.Handle ?? IntPtr.Zero,
            szTip = "Сойка — личный браузер",
            szInfo = "",
            szInfoTitle = "",
        };
    }

    private void AddIcon()
    {
        if (_added) return;
        var data = BuildData();
        _added = Shell_NotifyIconW(NimAdd, ref data);
        if (!_added)
        {
            // проводник мог ещё не поднять панель задач — попробуем позже
            _ = Task.Delay(1500).ContinueWith(_ =>
            {
                if (_disposed || _added) return;
                var retry = BuildData();
                _added = Shell_NotifyIconW(NimAdd, ref retry);
            });
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmTray)
        {
            var code = (int)(lParam.ToInt64() & 0xFFFF);
            if (code == WmLButtonUp || code == WmLButtonDblClk)
            {
                _onShow();
                handled = true;
            }
            else if (code == WmRButtonUp || code == WmContextMenu)
            {
                ShowMenu();
                handled = true;
            }
            return IntPtr.Zero;
        }

        if (_taskbarCreated != 0 && (uint)msg == _taskbarCreated)
        {
            _added = false;
            AddIcon();
        }

        return IntPtr.Zero;
    }

    private void ShowMenu()
    {
        var menu = CreatePopupMenu();
        if (menu == IntPtr.Zero) return;

        try
        {
            AppendMenuW(menu, MfString, new UIntPtr(1), "Показать Сойку");
            AppendMenuW(menu, MfString, new UIntPtr(2), "Новая вкладка");
            AppendMenuW(menu, MfSeparator, UIntPtr.Zero, null);
            AppendMenuW(menu, MfString, new UIntPtr(3), "Выход");

            GetCursorPos(out var point);
            SetForegroundWindow(_hwnd);
            var command = TrackPopupMenuEx(menu, TpmRightButton | TpmBottomAlign | TpmNonotify,
                point.X, point.Y, _hwnd, IntPtr.Zero);
            PostMessageW(_hwnd, 0, IntPtr.Zero, IntPtr.Zero); // по рекомендации MSDN, чтобы меню закрывалось по клику мимо

            switch (command)
            {
                case 1: _onShow(); break;
                case 2: _onNewTab(); break;
                case 3: _onExit(); break;
            }
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_added)
        {
            var data = BuildData();
            Shell_NotifyIconW(NimDelete, ref data);
            _added = false;
        }

        _source?.RemoveHook(WndProc);
        _icon?.Dispose();
    }
}
