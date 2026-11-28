using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using Windows.UI.Notifications;

namespace MailHub.Services;

/// <summary>
/// 新邮件通知，两条系统通道（WinRT Toast 优先，AppNotification 兜底）：
/// 未打包应用登记好 AUMID + 开始菜单快捷方式后，WinRT Toast 是兼容性最好的一条；
/// WinAppSDK 的 Register() 在部分环境会被拒绝，所以放在第二顺位。
/// </summary>
public static class NotificationService
{
    private enum Channel
    {
        None,
        WinAppSdk,
        LegacyToast
    }

    private static AppNotificationManager? _manager;
    private static ToastNotifier? _legacyNotifier;
    private static Channel _channel = Channel.None;
    private static bool _tried;

    /// <summary>是否走原生（系统）通知。</summary>
    public static bool IsAvailable => _channel is Channel.WinAppSdk or Channel.LegacyToast;

    /// <summary>注册失败的原因（可用时为 null），设置页会显示出来。</summary>
    public static string? LastError { get; private set; }

    /// <summary>当前实际使用的通道名称，用于设置页文案。</summary>
    public static string ChannelName => _channel switch
    {
        Channel.WinAppSdk => "Windows 系统通知（Windows App SDK）",
        Channel.LegacyToast => "Windows 系统通知（WinRT Toast）",
        _ => "不可用"
    };

    /// <summary>通知被点击（用户从通知中心或卡片点进来）时触发。</summary>
    public static event EventHandler? Invoked;

    public static void Initialize()
    {
        if (_tried) return;
        _tried = true;

        // 1) WinRT 经典 Toast 通道：未打包应用只要登记好 AUMID + 开始菜单快捷方式就能用，
        //    比 AppNotification 更容易真正送达（后者注册「成功」但可能压根没落到通知平台）
        try
        {
            _legacyNotifier = CreateLegacyNotifier();

            // Setting 只是参考：某些系统上还没建通知设置项时读它会报 0x80070490，
            // 这不代表发不出去，所以读失败就乐观地继续，真正的问题留到 Show 时暴露
            var setting = NotificationSetting.Enabled;
            try
            {
                setting = _legacyNotifier.Setting;
            }
            catch (Exception probe)
            {
                AppLog.Info("读取通知设置失败（不影响发送）：" + Describe(probe));
            }

            if (setting == NotificationSetting.DisabledForApplication)
            {
                throw new InvalidOperationException("系统里 MailHub 的通知被手动关闭了");
            }

            _channel = Channel.LegacyToast;
            LastError = null;
            AppLog.Info($"系统通知已启用（WinRT Toast，AUMID={AppRegistration.Aumid}，Setting={setting}）");
            return;
        }
        catch (Exception ex)
        {
            _legacyNotifier = null;
            LastError = Describe(ex);
            AppLog.Info("WinRT Toast 通道不可用，尝试 AppNotification 通道：" + Describe(ex));
        }

        // 2) Windows App SDK 通道
        try
        {
            _manager = AppNotificationManager.Default;
            _manager.NotificationInvoked += (_, args) =>
            {
                AppLog.Info("通知被点击：" + args.Arguments);
                Invoked?.Invoke(null, EventArgs.Empty);
            };
            _manager.Register();
            _channel = Channel.WinAppSdk;
            LastError = null;
            AppLog.Info($"系统通知已启用（AppNotification，AUMID={AppRegistration.Aumid}）");
            return;
        }
        catch (Exception ex)
        {
            LastError = Describe(ex);
            _manager = null;
            AppLog.Info("AppNotification 通道也不可用：" + Describe(ex));
        }

        // 两条系统通道都不可用：只记日志，不再弹自绘卡片
        _channel = Channel.None;
    }

    /// <summary>先按显式 AUMID 建 notifier，失败再退回「进程默认 AUMID」版本。</summary>
    private static ToastNotifier CreateLegacyNotifier()
    {
        try
        {
            return ToastNotificationManager.CreateToastNotifier(AppRegistration.Aumid);
        }
        catch (Exception ex)
        {
            AppLog.Info("CreateToastNotifier(AUMID) 失败，改用进程默认 AUMID：" + Describe(ex));
            return ToastNotificationManager.CreateToastNotifier();
        }
    }

    /// <summary>异常的可读描述：类型名 + 消息（+ 内层异常），空消息也不会只剩「未知原因」。</summary>
    private static string Describe(Exception ex)
    {
        var text = ex.GetType().Name;
        if (!string.IsNullOrWhiteSpace(ex.Message)) text += " " + FirstLine(ex.Message);
        if (ex.InnerException is { } inner && !string.IsNullOrWhiteSpace(inner.Message))
        {
            text += " / " + inner.GetType().Name + " " + FirstLine(inner.Message);
        }
        if (ex.HResult != 0) text += $" (0x{ex.HResult:X8})";
        return text;
    }

    private static string FirstLine(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "未知原因";
        foreach (var line in text.Split('\n', '\r'))
        {
            var t = line.Trim().TrimEnd('。', '.', '，', ',', '；', ';');
            if (t.Length > 0) return t.Length > 120 ? t.Substring(0, 120) + "…" : t;
        }
        return "未知原因";
    }

    public static void ShowNewMail(int count, string? latestFrom, string? latestSubject)
    {
        if (count <= 0) return;

        var title = count == 1 ? "收到 1 封新邮件" : $"收到 {count} 封新邮件";
        var body = string.IsNullOrWhiteSpace(latestSubject)
            ? "打开 MailHub 查看"
            : $"{Trim(latestFrom)}：{Trim(latestSubject)}";

        Send(title, body, "open-inbox");
    }

    /// <summary>发一条普通系统提示（例如「已最小化到托盘」）。</summary>
    public static void ShowInfo(string title, string body) => Send(title, body, "open-inbox");

    private static void Send(string title, string body, string action)
    {
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "mailhub-icon.png");
        if (!File.Exists(icon)) icon = null;

        // 发送前记下平台最近一次接收时间，2.5 秒后对比，判断这条到底有没有被接住
        var receivedBefore = ReadLastAddedTime();

        switch (_channel)
        {
            case Channel.LegacyToast:
                try
                {
                    _legacyNotifier!.Show(BuildToastXml(title, body, icon));
                    AppLog.Info($"已发送系统通知（WinRT Toast）：{title}");
                    VerifyDelivery(receivedBefore, title);
                    return;
                }
                catch (Exception ex)
                {
                    AppLog.Error("WinRT Toast 发送失败，改用 AppNotification", ex);
                    break;
                }

            case Channel.WinAppSdk:
                try
                {
                    var builder = new AppNotificationBuilder()
                        .AddText(title)
                        .AddText(body)
                        .AddArgument("action", action);
                    if (icon is not null) builder.SetAppLogoOverride(new Uri(icon), AppNotificationImageCrop.Circle);

                    _manager!.Show(builder.BuildNotification());
                    AppLog.Info($"已发送系统通知（AppNotification）：{title}");
                    VerifyDelivery(receivedBefore, title);
                    return;
                }
                catch (Exception ex)
                {
                    AppLog.Error("AppNotification 发送失败", ex);
                    break;
                }
        }

        AppLog.Info($"没有可用的系统通知通道，这条提醒只写日志：{title} · {body}");
    }

    private static bool DeliveredAtLeastOnce;

    /// <summary>
    /// 核对系统是否真的接住了这条通知：通知平台的 <c>LastNotificationAddedTime</c> 会刷新。
    /// 没刷新只记日志（不再补自绘卡片），方便日后排查系统侧的横幅抑制。
    /// </summary>
    private static void VerifyDelivery(long before, string title)
    {
        if (DeliveredAtLeastOnce) return;
        DeliveredAtLeastOnce = true;

        _ = Task.Run(async () =>
        {
            await Task.Delay(2500);

            var after = ReadLastAddedTime();
            if (after > before) return;

            AppLog.Info($"通知平台没有接收这条通知（LastNotificationAddedTime 未变化：{before} → {after}）：{title}");
        });
    }

    /// <summary>读通知平台记录的「最近一次接收通知的时间」，读不到返回 0。</summary>
    private static long ReadLastAddedTime()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Notifications\Settings\" + AppRegistration.Aumid);
            if (key?.GetValue("LastNotificationAddedTime") is { } raw)
            {
                return Convert.ToInt64(raw);
            }
        }
        catch
        {
            // 读不到就退回「当作已送达」，避免因自检本身出错而重复弹卡片
            return long.MaxValue;
        }

        return 0;
    }

    /// <summary>通知平台是否已经认识这个 AUMID（送达过一次就会建这个键）。</summary>
    private static bool IsRegisteredInNotificationCenter()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Notifications\Settings\" + AppRegistration.Aumid);
            return key is not null;
        }
        catch
        {
            return true;
        }
    }

    /// <summary>拼 WinRT Toast 的 XML（ToastGeneric 模板，带应用图标，点击回到主窗口）。</summary>
    private static ToastNotification BuildToastXml(string title, string body, string? iconPath)
    {
        var xml = new Windows.Data.Xml.Dom.XmlDocument();
        var image = iconPath is null
            ? string.Empty
            : $"<image placement=\"appLogoOverride\" hint-crop=\"circle\" src=\"file:///{iconPath.Replace("\\", "/")}\"/>";

        xml.LoadXml($"""
            <toast activationType="foreground" scenario="default">
              <visual>
                <binding template="ToastGeneric">
                  <text>{Escape(title)}</text>
                  <text>{Escape(body)}</text>
                  {image}
                </binding>
              </visual>
              <audio silent="true"/>
            </toast>
            """);

        var toast = new ToastNotification(xml);
        toast.Activated += (_, _) =>
        {
            AppLog.Info("WinRT Toast 被点击");
            AppServices.Post(() =>
            {
                if (App.Shell is MainWindow shell) shell.ShowFromTray();
            });
        };
        toast.Failed += (_, args) =>
            AppLog.Info("WinRT Toast 发送失败：" + args.ErrorCode);
        return toast;
    }

    private static string Escape(string text) => text
        .Replace("&", "&amp;")
        .Replace("<", "&lt;")
        .Replace(">", "&gt;")
        .Replace("\"", "&quot;");

    private static string Trim(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "(无主题)";
        var t = text.Trim().Replace('\r', ' ').Replace('\n', ' ');
        return t.Length <= 60 ? t : t.Substring(0, 60) + "…";
    }
}
