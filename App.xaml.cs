using System.Runtime.InteropServices;
using MailHub.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace MailHub;

public partial class App : Application
{
    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    public static Window? Shell { get; private set; }

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) =>
        {
            AppLog.Error("未处理异常", e.Exception);
            e.Handled = true;
        };
    }

    private static void Trace(string msg)
    {
        var path = System.IO.Path.Combine(AppContext.BaseDirectory, "startup-trace.log");
        try
        {
            System.IO.File.AppendAllText(path, $"{DateTimeOffset.Now:HH:mm:ss.fff} {msg}{Environment.NewLine}");
        }
        catch { /* ignore */ }
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        Trace("OnLaunched begin");

        // 必须先于任何窗口创建，通知与任务栏才会归到 "MailHub" 这个身份上
        AppRegistration.SetProcessAumid();
        AppServices.UiQueue = DispatcherQueue.GetForCurrentThread();

        try
        {
            await AppServices.InitializeAsync();
            Trace("InitializeAsync ok dir=" + AppServices.DataDirectory);
        }
        catch (Exception ex)
        {
            AppServices.StartupError = ex.Message;
            Trace("InitializeAsync FAILED: " + ex);
            AppLog.Error("初始化失败", ex);
        }

        try
        {
            Shell = new MainWindow();
            Shell.Activate();
            Trace("MainWindow activated");
        }
        catch (Exception ex)
        {
            Trace("MainWindow FAILED: " + ex);
        }

        // 通知身份（AUMID + 开始菜单快捷方式）：让「设置 → 通知」里能出现 MailHub
        AppRegistration.EnsureRegistered();

        // 通知通道：注册失败会自动降级（只写日志，不弹通知）
        NotificationService.Initialize();
        NotificationService.Invoked += (_, _) => AppServices.Post(BringToFront);
    }

    /// <summary>用户点击通知时把主窗口拉到前台。</summary>
    private static void BringToFront()
    {
        try
        {
            if (Shell is not MainWindow window) return;
            window.Activate();
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
            SetForegroundWindow(hwnd);
        }
        catch (Exception ex)
        {
            AppLog.Error("激活主窗口失败", ex);
        }
    }
}
