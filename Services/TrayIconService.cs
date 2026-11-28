using System.Runtime.InteropServices;

namespace MailHub.Services;

/// <summary>
/// 系统托盘图标（托盘 + 悬停提示 + 右键菜单），纯 Win32 Shell_NotifyIcon 实现，
/// 不依赖任何第三方 UI 库，未打包应用也能用。
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private const int WM_DESTROY = 0x0002;
    private const int WM_CLOSE = 0x0010;
    private const int WM_COMMAND = 0x0111;
    private const int WM_TRAYICON = 0x0400 + 1024; // WM_APP + 1024
    private const int WM_LBUTTONUP = 0x0202;
    private const int WM_LBUTTONDBLCLK = 0x0203;
    private const int WM_RBUTTONUP = 0x0205;
    private const int WM_NULL = 0x0000;

    private const int NIM_ADD = 0x0;
    private const int NIM_MODIFY = 0x1;
    private const int NIM_DELETE = 0x2;
    private const int NIM_SETVERSION = 0x4;

    private const int NIF_MESSAGE = 0x1;
    private const int NIF_ICON = 0x2;
    private const int NIF_TIP = 0x4;

    private const int IMAGE_ICON = 1;
    private const int LR_LOADFROMFILE = 0x0010;
    private const int LR_DEFAULTSIZE = 0x0040;

    private const int MF_STRING = 0x0;
    private const int MF_SEPARATOR = 0x800;
    private const int TPM_RETURNCMD = 0x0100;
    private const int TPM_RIGHTBUTTON = 0x0002;

    private const int ID_OPEN = 1001;
    private const int ID_SYNC = 1002;
    private const int ID_EXIT = 1003;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public int uID;
        public int uFlags;
        public int uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public int dwState;
        public int dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public int uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public int dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASS
    {
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Shell_NotifyIconW(int message, ref NOTIFYICONDATA data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassW(ref WNDCLASS wc);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(int exStyle, string className, string windowName,
        int style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadImageW(IntPtr instance, string name, int type, int cx, int cy, int load);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenuW(IntPtr menu, int flags, int id, string text);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr menu);

    [DllImport("user32.dll")]
    private static extern int TrackPopupMenu(IntPtr menu, int flags, int x, int y, int reserved, IntPtr hWnd, IntPtr rect);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT point);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? name);

    private readonly WndProcDelegate _proc; // 必须保持引用，否则委托被 GC 后崩溃
    private IntPtr _hwnd;
    private IntPtr _icon;
    private string _iconPath = string.Empty;
    private string _tip = "MailHub";
    private bool _disposed;

    /// <summary>左键单击 / 双击托盘图标。</summary>
    public event EventHandler? OpenRequested;

    /// <summary>右键菜单「立即同步全部账号」。</summary>
    public event EventHandler? SyncRequested;

    /// <summary>右键菜单「退出」。</summary>
    public event EventHandler? ExitRequested;

    public bool IsCreated { get; private set; }

    public TrayIconService()
    {
        _proc = WndProc;
    }

    public bool Create(string iconPath, string tooltip)
    {
        _iconPath = iconPath;
        _tip = tooltip;
        if (_disposed) return false;

        try
        {
            var instance = GetModuleHandleW(null);
            var wc = new WNDCLASS
            {
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc),
                lpszClassName = "MailHubTrayWnd",
                hInstance = instance
            };
            RegisterClassW(ref wc); // 类已存在时返回 0，无害

            _hwnd = CreateWindowExW(0, "MailHubTrayWnd", "MailHubTray", 0, 0, 0, 0, 0,
                new IntPtr(-3) /* HWND_MESSAGE */, IntPtr.Zero, instance, IntPtr.Zero);

            if (_hwnd == IntPtr.Zero)
            {
                AppLog.Info("托盘：消息窗口创建失败，错误码 " + Marshal.GetLastWin32Error());
                return false;
            }

            if (!string.IsNullOrEmpty(iconPath) && File.Exists(iconPath))
            {
                _icon = LoadImageW(IntPtr.Zero, iconPath, IMAGE_ICON, 0, 0, LR_LOADFROMFILE | LR_DEFAULTSIZE);
                if (_icon == IntPtr.Zero)
                    AppLog.Info("托盘：图标加载失败，错误码 " + Marshal.GetLastWin32Error());
            }

            var data = BuildData();
            if (!Shell_NotifyIconW(NIM_ADD, ref data))
            {
                AppLog.Info("托盘：Shell_NotifyIcon 添加失败，错误码 " + Marshal.GetLastWin32Error());
                return false;
            }

            data.uVersion = 4; // NOTIFYICON_VERSION_4
            Shell_NotifyIconW(NIM_SETVERSION, ref data);

            IsCreated = true;
            AppLog.Info("托盘图标已创建");
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error("创建托盘图标失败", ex);
            return false;
        }
    }

    private NOTIFYICONDATA BuildData() => new()
    {
        cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
        hWnd = _hwnd,
        uID = 1,
        uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
        uCallbackMessage = WM_TRAYICON,
        hIcon = _icon,
        szTip = Truncate(_tip, 120),
        szInfo = string.Empty,
        szInfoTitle = string.Empty
    };

    /// <summary>更新悬停提示（例如未读数变化）。</summary>
    public void UpdateTooltip(string tooltip)
    {
        _tip = tooltip;
        if (!IsCreated) return;

        try
        {
            var data = BuildData();
            data.uFlags = NIF_TIP;
            Shell_NotifyIconW(NIM_MODIFY, ref data);
        }
        catch (Exception ex)
        {
            AppLog.Error("更新托盘提示失败", ex);
        }
    }

    private IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case WM_TRAYICON:
                var mouse = (int)lParam & 0xFFFF;
                if (mouse is WM_LBUTTONUP or WM_LBUTTONDBLCLK)
                {
                    AppServices.Post(() => OpenRequested?.Invoke(this, EventArgs.Empty));
                    return IntPtr.Zero;
                }
                if (mouse == WM_RBUTTONUP)
                {
                    ShowMenu();
                    return IntPtr.Zero;
                }
                break;

            case WM_COMMAND:
                var id = (int)wParam & 0xFFFF;
                if (id == ID_OPEN) AppServices.Post(() => OpenRequested?.Invoke(this, EventArgs.Empty));
                else if (id == ID_SYNC) AppServices.Post(() => SyncRequested?.Invoke(this, EventArgs.Empty));
                else if (id == ID_EXIT) AppServices.Post(() => ExitRequested?.Invoke(this, EventArgs.Empty));
                return IntPtr.Zero;

            case WM_CLOSE:
                return IntPtr.Zero;

            case WM_DESTROY:
                return IntPtr.Zero;
        }

        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private void ShowMenu()
    {
        var menu = CreatePopupMenu();
        if (menu == IntPtr.Zero) return;

        try
        {
            AppendMenuW(menu, MF_STRING, ID_OPEN, "打开主窗口");
            AppendMenuW(menu, MF_STRING, ID_SYNC, "立即同步全部账号");
            AppendMenuW(menu, MF_SEPARATOR, 0, string.Empty);
            AppendMenuW(menu, MF_STRING, ID_EXIT, "退出 MailHub");

            GetCursorPos(out var pt);
            SetForegroundWindow(_hwnd);
            var cmd = TrackPopupMenu(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON, pt.X, pt.Y, 0, _hwnd, IntPtr.Zero);
            PostMessageW(_hwnd, WM_NULL, IntPtr.Zero, IntPtr.Zero);

            if (cmd == ID_OPEN) AppServices.Post(() => OpenRequested?.Invoke(this, EventArgs.Empty));
            else if (cmd == ID_SYNC) AppServices.Post(() => SyncRequested?.Invoke(this, EventArgs.Empty));
            else if (cmd == ID_EXIT) AppServices.Post(() => ExitRequested?.Invoke(this, EventArgs.Empty));
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    private static string Truncate(string text, int max)
        => text.Length <= max ? text : text[..max];

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try
        {
            if (IsCreated)
            {
                var data = BuildData();
                Shell_NotifyIconW(NIM_DELETE, ref data);
                IsCreated = false;
            }
            if (_hwnd != IntPtr.Zero)
            {
                DestroyWindow(_hwnd);
                _hwnd = IntPtr.Zero;
            }
            if (_icon != IntPtr.Zero)
            {
                DestroyIcon(_icon);
                _icon = IntPtr.Zero;
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("销毁托盘图标失败", ex);
        }
    }
}
