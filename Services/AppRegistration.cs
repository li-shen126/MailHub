using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace MailHub.Services;

/// <summary>
/// 让「未打包」的 MailHub 拥有一个稳定的应用身份（AUMID），这样：
/// 1) Windows 设置 → 系统 → 通知 里能出现 "MailHub" 这一项，可以单独开关；
/// 2) 通知中心的横幅能显示应用名与图标，点通知能把窗口唤起来。
/// 做法（未打包应用的官方做法）：写 HKCU 的 AppUserModelId 键 + 建一个带 AUMID 的开始菜单快捷方式
/// + 设置进程显式 AUMID。全部是尽力而为，失败只记日志，不影响主功能。
/// </summary>
public static class AppRegistration
{
    public const string Aumid = "MailHub.MailClient";
    public const string DisplayName = "MailHub";

    private static bool _done;

    /// <summary>AUMID 注册是否成功（决定「设置 → 通知」里能不能看到 MailHub）。</summary>
    public static bool Registered { get; private set; }

    /// <summary>注册失败的原因，供设置页显示。</summary>
    public static string? LastError { get; private set; }

    public static string IconPath => Path.Combine(AppContext.BaseDirectory, "Assets", "mailhub.ico");
    public static string IconPngPath => Path.Combine(AppContext.BaseDirectory, "Assets", "mailhub-icon.png");
    public static string ExecutablePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "MailHub.exe");

    /// <summary>进程级 AUMID，必须在创建任何窗口之前设置（App.OnLaunched 第一步）。</summary>
    public static void SetProcessAumid()
    {
        try
        {
            var hr = SetCurrentProcessExplicitAppUserModelID(Aumid);
            if (hr != 0) AppLog.Info($"设置进程 AUMID 返回 HRESULT=0x{hr:X8}");
        }
        catch (Exception ex)
        {
            AppLog.Error("设置进程 AUMID 失败", ex);
        }
    }

    /// <summary>注册 AUMID 键与开始菜单快捷方式；重复调用只执行一次。</summary>
    public static void EnsureRegistered()
    {
        if (_done) return;
        _done = true;

        WriteAumidKey();
        CreateStartMenuShortcut();
    }

    /// <summary>卸载时清理（目前只在「设置」里被调用，可选）。</summary>
    public static void Unregister()
    {
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree($@"Software\Classes\AppUserModelId\{Aumid}", throwOnMissingSubKey: false);
            var lnk = ShortcutPath();
            if (File.Exists(lnk)) File.Delete(lnk);
            AppLog.Info("已移除通知身份注册");
        }
        catch (Exception ex)
        {
            AppLog.Error("移除通知身份注册失败", ex);
        }
    }

    private static void WriteAumidKey()
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey($@"Software\Classes\AppUserModelId\{Aumid}");
            key.SetValue("DisplayName", DisplayName, RegistryValueKind.String);
            // 图标跟着当前 exe 目录走：换了安装目录（或删掉了旧目录）时下一次启动会自动纠正，
            // 否则通知/设置页会指向一个不存在的路径，甚至导致通知注册失败
            key.SetValue("IconUri", IconForRegistration, RegistryValueKind.String);
            key.SetValue("IconBackgroundColor", "0", RegistryValueKind.String);
            // 1 = 在「通知」设置页里显示这个应用
            key.SetValue("ShowInSettings", 1, RegistryValueKind.DWord);
            Registered = true;
            LastError = null;
            AppLog.Info("已注册通知身份 AUMID=" + Aumid + " IconUri=" + IconForRegistration);
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            AppLog.Error("写 AppUserModelId 注册表失败", ex);
        }
    }

    /// <summary>登记用的图标路径：优先 ico，没有就退回 png，再没有就用 exe 自身。</summary>
    private static string IconForRegistration
    {
        get
        {
            if (File.Exists(IconPath)) return IconPath;
            if (File.Exists(IconPngPath)) return IconPngPath;
            return ExecutablePath;
        }
    }

    private static string ShortcutPath()
    {
        var programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        return Path.Combine(programs, DisplayName + ".lnk");
    }

    /// <summary>建一个指向本 exe、并带上 AUMID 属性的开始菜单快捷方式。</summary>
    private static void CreateStartMenuShortcut()
    {
        object? link = null;
        try
        {
            var type = Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"));
            if (type is null) return;
            link = Activator.CreateInstance(type);
            if (link is not IShellLinkW shellLink) return;

            shellLink.SetPath(ExecutablePath);
            shellLink.SetWorkingDirectory(Path.GetDirectoryName(ExecutablePath) ?? AppContext.BaseDirectory);
            shellLink.SetIconLocation(IconForRegistration, 0);
            shellLink.SetDescription("MailHub 多邮箱聚合管理");

            // 顺序很重要：先把 PKEY_AppUserModel_Id 写进属性存储，最后再 Save 落地。
            // 先 Save 再 SetValue 的写法在部分系统上会导致 lnk 里没有 AUMID，
            // 而缺少 AUMID 的快捷方式等于没有登记，通知就弹不出来。
            if (link is IPropertyStore store)
            {
                var key = PKEY_AppUserModel_Id;
                var value = PropVariant.FromString(Aumid);
                try
                {
                    store.SetValue(ref key, ref value);
                    store.Commit();
                }
                finally
                {
                    value.Clear();
                }
            }

            ((IPersistFile)shellLink).Save(ShortcutPath(), true);

            AppLog.Info("已创建开始菜单快捷方式：" + ShortcutPath());
        }
        catch (Exception ex)
        {
            AppLog.Error("创建开始菜单快捷方式失败", ex);
        }
        finally
        {
            if (link is not null && Marshal.IsComObject(link)) Marshal.ReleaseComObject(link);
        }
    }

    // ---------------- Win32 / COM ----------------

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(
        [MarshalAs(UnmanagedType.LPWStr)] string appId);

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey
    {
        public Guid FormatId;
        public uint PropertyId;

        public static PropertyKey AppUserModelId => new()
        {
            FormatId = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"),
            PropertyId = 5
        };
    }

    private static readonly PropertyKey PKEY_AppUserModel_Id = PropertyKey.AppUserModelId;

    /// <summary>PROPVARIANT 的托管镜像（x64 下 24 字节）。</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariant
    {
        public ushort vt;
        public ushort reserved1;
        public ushort reserved2;
        public ushort reserved3;
        public IntPtr pointer;
        public IntPtr extra1;
        public IntPtr extra2;

        public const ushort VT_LPWSTR = 31;

        public static PropVariant FromString(string value)
        {
            var buffer = Marshal.StringToCoTaskMemUni(value);
            return new PropVariant { vt = VT_LPWSTR, pointer = buffer };
        }

        public void Clear()
        {
            if (pointer != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(pointer);
                pointer = IntPtr.Zero;
            }
            vt = 0;
        }
    }

    [ComImport]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder file, int cch, IntPtr pfd, uint flags);
        void GetIDList(out IntPtr idList);
        void SetIDList(IntPtr idList);
        void GetDescription([MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder name, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder dir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        void GetArguments([MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder args, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        void GetHotkey(out short hotkey);
        void SetHotkey(short hotkey);
        void GetShowCmd(out int showCmd);
        void SetShowCmd(int showCmd);
        void GetIconLocation([MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder icon, int cch, out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string icon, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pathRel, uint reserved);
        void Resolve(IntPtr hwnd, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
    }

    [ComImport]
    [Guid("0000010b-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPersistFile
    {
        void GetClassID(out Guid classId);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string fileName, uint mode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string? fileName, [MarshalAs(UnmanagedType.Bool)] bool remember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string fileName);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string fileName);
    }

    [ComImport]
    [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        void GetCount(out uint count);
        void GetAt(uint index, out PropertyKey key);
        void GetValue(ref PropertyKey key, out PropVariant value);
        void SetValue(ref PropertyKey key, ref PropVariant value);
        void Commit();
    }
}
