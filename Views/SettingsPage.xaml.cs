using System;
using System.IO;
using System.Threading.Tasks;
using MailHub.Models;
using MailHub.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Windows.System;

namespace MailHub.Views;

public sealed partial class SettingsPage : Page
{
    private bool _loading;

    public SettingsPage()
    {
        InitializeComponent();
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        _loading = true;
        try
        {
            var s = AppServices.Settings;
            IntervalBox.Value = s.SyncIntervalMinutes;
            LimitBox.Value = s.FetchLimit;
            CacheBodiesSwitch.IsOn = s.CacheBodies;
            MarkReadSwitch.IsOn = s.MarkReadOnOpen;
            ThemeCombo.SelectedIndex = s.Theme switch
            {
                "light" => 1,
                "dark" => 2,
                _ => 0
            };

            DataPathText.Text = "数据目录：" + AppServices.DataDirectory + "　·　" + await DescribeCacheAsync();

            var version = typeof(SettingsPage).Assembly.GetName().Version;
            VersionText.Text = version is null
                ? "版本 0.1.0"
                : $"版本 {version.Major}.{version.Minor}.{version.Build}";

            NotifySwitch.IsOn = s.NotifyOnNewMail;
            NotifyStatusText.Text = NotificationService.IsAvailable
                ? "通道：" + NotificationService.ChannelName + "　·　应用身份 " + AppRegistration.Aumid +
                  (AppRegistration.Registered ? "（已登记）" : "（登记失败）")
                : "系统通知通道不可用：" + (NotificationService.LastError ?? "未知原因");

            StartupSwitch.IsOn = StartupService.IsEnabled();
            TraySwitch.IsOn = s.CloseToTray;

            var trayOk = App.Shell is MainWindow shell && shell.IsTrayAvailable;
            TrayStatusText.Text = trayOk
                ? "托盘已就绪：悬停看未读数，右键可立即同步或退出。"
                : "托盘在本机没能注册（受限账户会被系统拒绝）；关窗口仍会收起，双击 exe 可回到窗口。";

            var hasDemo = await DemoDataService.HasDemoAsync();
            DemoSwitch.IsOn = hasDemo;
            DemoStatusText.Text = hasDemo
                ? "演示数据已开启（3 个假账号 + 10 封邮件，其中 2 封在「垃圾邮件」）。"
                : "开启后写入 3 个假账号和 10 封假邮件，用来预览界面；关闭会立即删除。";
        }
        finally
        {
            _loading = false;
        }
    }

    /// <summary>数据目录里的文件数与占用，压成一行小字。</summary>
    private static async Task<string> DescribeCacheAsync()
    {
        await Task.Yield();
        long size = 0;
        var count = 0;
        try
        {
            if (Directory.Exists(AppServices.DataDirectory))
            {
                foreach (var file in Directory.EnumerateFiles(AppServices.DataDirectory, "*", SearchOption.AllDirectories))
                {
                    try
                    {
                        size += new FileInfo(file).Length;
                        count++;
                    }
                    catch { /* 忽略被占用的文件 */ }
                }
            }
        }
        catch { /* 忽略枚举失败 */ }

        return $"{count} 个文件，{size / 1024.0 / 1024.0:F1} MB";
    }

    private async void Settings_Changed(object sender, object e)
    {
        if (_loading) return;

        var s = AppServices.Settings;
        s.SyncIntervalMinutes = (int)Math.Round(double.IsNaN(IntervalBox.Value) ? 0 : IntervalBox.Value);
        s.FetchLimit = (int)Math.Round(double.IsNaN(LimitBox.Value) ? 80 : LimitBox.Value);
        s.CacheBodies = CacheBodiesSwitch.IsOn;
        s.MarkReadOnOpen = MarkReadSwitch.IsOn;
        s.NotifyOnNewMail = NotifySwitch.IsOn;
        s.CloseToTray = TraySwitch.IsOn;

        await AppServices.Db.SaveSettingsAsync(s);
        App.Shell?.DispatcherQueue.TryEnqueue(() =>
        {
            if (App.Shell is MainWindow window) window.StartAutoSync();
        });
        FlashSaved();
    }

    private async void Theme_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;

        var theme = ThemeCombo.SelectedIndex switch
        {
            1 => "light",
            2 => "dark",
            _ => "system"
        };
        AppServices.Settings.Theme = theme;
        await AppServices.Db.SaveSettingsAsync(AppServices.Settings);

        if (App.Shell is MainWindow window) window.ApplyTheme();
        FlashSaved();
    }

    private void TestNotify_Click(object sender, RoutedEventArgs e)
    {
        NotificationService.ShowNewMail(1, "MailHub 团队", "这是一条测试通知，点击可回到主窗口。");
        NotifyStatusText.Text = NotificationService.IsAvailable
            ? "已发送（" + NotificationService.ChannelName + "）。没看到就点「通知设置」检查 MailHub 的开关与「横幅」选项。"
            : "系统通知通道不可用，这一次只能写进日志。";
    }

    private async void OpenNotifySettings_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await Launcher.LaunchUriAsync(new Uri("ms-settings:notifications"));
        }
        catch (Exception ex)
        {
            AppLog.Error("打开通知设置失败", ex);
            NotifyStatusText.Text = "打不开系统通知设置：" + ex.Message;
        }
    }

    private void ReRegister_Click(object sender, RoutedEventArgs e)
    {
        AppRegistration.Unregister();
        AppRegistration.EnsureRegistered();

        NotifyStatusText.Text = AppRegistration.Registered
            ? "应用身份已重新登记（" + AppRegistration.Aumid + "），重启 MailHub 后生效。"
            : "应用身份登记失败：" + (AppRegistration.LastError ?? "未知原因");
        FlashSaved();
    }

    private async void Startup_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;

        var want = StartupSwitch.IsOn;
        if (!StartupService.SetEnabled(want))
        {
            _loading = true;
            StartupSwitch.IsOn = !want;
            _loading = false;
            SavedBar.Severity = InfoBarSeverity.Error;
            SavedBar.Title = "写入启动项失败";
            SavedBar.Message = "详情见 logs\\mailhub.log";
            FlashSaved();
            return;
        }

        AppServices.Settings.StartWithWindows = want;
        await AppServices.Db.SaveSettingsAsync(AppServices.Settings);
        FlashSaved();
    }

    private async void Demo_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;

        var want = DemoSwitch.IsOn;
        if (want)
        {
            var count = await DemoDataService.SeedAsync();
            DemoStatusText.Text = $"演示模式已开启：3 个假账号、{count} 封假邮件（含 2 封垃圾邮件）。";
        }
        else
        {
            var removed = await DemoDataService.ClearAsync();
            DemoStatusText.Text = removed > 0
                ? $"演示数据已删除（{removed} 个演示账号及其邮件），真实账号不受影响。"
                : DemoDataService.DescribeState(false);
        }

        AppServices.Post(() =>
        {
            AppServices.RaiseAccountsChanged();
            AppServices.RaiseMessagesChanged();
        });
        FlashSaved();
    }

    private async void DemoReset_Click(object sender, RoutedEventArgs e)
    {
        var count = await DemoDataService.SeedAsync();
        _loading = true;
        DemoSwitch.IsOn = true;
        _loading = false;
        DemoStatusText.Text = $"演示数据已重新生成：3 个假账号、{count} 封假邮件。";
        AppServices.Post(() =>
        {
            AppServices.RaiseAccountsChanged();
            AppServices.RaiseMessagesChanged();
        });
    }

    private async void DemoClear_Click(object sender, RoutedEventArgs e)
    {
        var removed = await DemoDataService.ClearAsync();
        _loading = true;
        DemoSwitch.IsOn = false;
        _loading = false;
        DemoStatusText.Text = $"演示数据已清空（删除 {removed} 个演示账号）。";
        AppServices.Post(() =>
        {
            AppServices.RaiseAccountsChanged();
            AppServices.RaiseMessagesChanged();
        });
    }

    private async void AuthorLink_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await Launcher.LaunchUriAsync(new Uri("https://github.com/li-shen126"));
        }
        catch (Exception ex)
        {
            AppLog.Error("打开作者主页失败", ex);
        }
    }

    private void FlashSaved()
    {
        SavedBar.IsOpen = false;
        SavedBar.IsOpen = true;
    }

    private async void Backup_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new Windows.Storage.Pickers.FileSavePicker
            {
                SuggestedFileName = $"mailhub-backup-{DateTime.Now:yyyyMMdd-HHmm}",
                SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary
            };
            picker.FileTypeChoices.Add("MailHub 备份", new List<string> { ".json" });
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(App.Shell));

            var file = await picker.PickSaveFileAsync();
            if (file is null) return;

            // 走 StorageFile 写，权限由文件选择器授予，不受数据目录/程序目录限制
            var (count, json) = await BackupService.BuildExportAsync();
            await Windows.Storage.FileIO.WriteTextAsync(file, json);
            SavedBar.Severity = InfoBarSeverity.Success;
            SavedBar.Title = $"已备份 {count} 个账号";
            SavedBar.Message = file.Path;
            FlashSaved();
        }
        catch (Exception ex)
        {
            AppLog.Error("备份账号失败", ex);
            SavedBar.Severity = InfoBarSeverity.Error;
            SavedBar.Title = "备份失败";
            SavedBar.Message = ex.Message;
            FlashSaved();
        }
    }

    private async void Restore_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker
            {
                SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary
            };
            picker.FileTypeFilter.Add(".json");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(App.Shell));

            var file = await picker.PickSingleFileAsync();
            if (file is null) return;

            var json = await Windows.Storage.FileIO.ReadTextAsync(file);
            var (added, skipped) = await BackupService.ImportJsonAsync(json);
            SavedBar.Severity = InfoBarSeverity.Success;
            SavedBar.Title = $"已恢复 {added} 个账号";
            SavedBar.Message = skipped > 0 ? $"另有 {skipped} 个已存在，已跳过。" : "全部导入完成。";
            FlashSaved();

            DataPathText.Text = "数据目录：" + AppServices.DataDirectory + "　·　" + await DescribeCacheAsync();
            AppServices.Post(() =>
            {
                AppServices.RaiseAccountsChanged();
                AppServices.RaiseMessagesChanged();
            });
        }
        catch (Exception ex)
        {
            AppLog.Error("恢复账号失败", ex);
            SavedBar.Severity = InfoBarSeverity.Error;
            SavedBar.Title = "恢复失败";
            SavedBar.Message = ex.Message;
            FlashSaved();
        }
    }

    private async void OpenDataFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(AppServices.DataDirectory);
            await Launcher.LaunchFolderPathAsync(AppServices.DataDirectory);
        }
        catch (Exception ex)
        {
            AppLog.Error("打开数据目录失败", ex);
        }
    }

    private async void ClearCache_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "清空邮件缓存？",
            Content = "将删除本地缓存的邮件与正文，账号和设置保留。下次同步会重新拉取。",
            PrimaryButtonText = "清空",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        await AppServices.Db.ClearCacheAsync();

        try
        {
            var raw = Path.Combine(AppServices.CacheDirectory, "raw");
            if (Directory.Exists(raw)) Directory.Delete(raw, true);
        }
        catch (Exception ex)
        {
            AppLog.Error("清理原始邮件目录失败", ex);
        }

        DataPathText.Text = "数据目录：" + AppServices.DataDirectory + "　·　" + await DescribeCacheAsync();
        AppServices.Post(() =>
        {
            AppServices.RaiseMessagesChanged();
            AppServices.RaiseAccountsChanged();
        });
    }
}
