using MailHub.Models;
using MailHub.Services;
using MailHub.Views;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;

namespace MailHub;

public sealed partial class MainWindow : Window
{
    private readonly List<object> _accountMenuItems = new();
    private DispatcherQueueTimer? _autoSyncTimer;
    private TrayIconService? _tray;
    private bool _suppressSelectionChanged;
    private bool _allowClose;
    private bool _trayTipShown;

    public MainWindow()
    {
        InitializeComponent();
        Title = "MailHub";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        try
        {
            SystemBackdrop = new MicaBackdrop { Kind = MicaKind.BaseAlt };
        }
        catch
        {
            // 系统不支持 Mica 时退回纯色背景
        }

        AppWindow.Resize(new SizeInt32(1340, 880));
        CenterOnScreen();
        SetupIcon();
        SetupTray();

        RootGrid.Loaded += OnRootLoaded;
        AppServices.AccountsChanged += (_, _) => _ = RefreshAccountMenuAsync();

        AppWindow.Closing += OnAppWindowClosing;

        Closed += (_, _) =>
        {
            _autoSyncTimer?.Stop();
            try { _tray?.Dispose(); } catch { /* 退出时忽略 */ }
        };
    }

    private static string IconPath => Path.Combine(AppContext.BaseDirectory, "Assets", "mailhub.ico");

    private void SetupIcon()
    {
        try
        {
            if (File.Exists(IconPath)) AppWindow.SetIcon(IconPath);
        }
        catch (Exception ex)
        {
            AppLog.Error("设置窗口图标失败", ex);
        }
    }

    private void SetupTray()
    {
        try
        {
            _tray = new TrayIconService();
            _tray.OpenRequested += (_, _) => ShowFromTray();
            _tray.SyncRequested += async (_, _) =>
            {
                if (AppServices.Sync.IsRunning) return;
                await AppServices.Sync.SyncAllAsync();
            };
            _tray.ExitRequested += (_, _) => ExitApp();

            if (!_tray.Create(IconPath, "MailHub · 多邮箱聚合管理"))
            {
                AppLog.Info("托盘图标不可用，应用其余功能不受影响");
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("初始化托盘图标失败", ex);
        }
    }

    /// <summary>点关闭按钮时收进托盘，而不是退出（可在设置里关掉这个行为）。</summary>
    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_allowClose) return;

        if (!AppServices.Settings.CloseToTray)
        {
            ExitApp();
            return;
        }

        args.Cancel = true;
        AppWindow.Hide();

        if (_trayTipShown) return;
        _trayTipShown = true;
        NotificationService.ShowInfo(
            "MailHub 还在后台运行",
            IsTrayAvailable
                ? "点任务栏右下角的 MailHub 图标可以重新打开；右键托盘图标可退出。"
                : "托盘图标在本机没能注册，双击 MailHub.exe 可以重新打开窗口。");
    }

    /// <summary>托盘图标是否真的注册成功了（受限环境可能被系统拒绝）。</summary>
    public bool IsTrayAvailable => _tray?.IsCreated == true;

    /// <summary>从托盘或通知把窗口叫回前台。</summary>
    public void ShowFromTray()
    {
        try
        {
            AppWindow.Show();
            Activate();
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            SetForegroundWindow(hwnd);
        }
        catch (Exception ex)
        {
            AppLog.Error("显示主窗口失败", ex);
        }
    }

    private void ExitApp()
    {
        _allowClose = true;
        try { _tray?.Dispose(); } catch { /* 忽略 */ }
        Close();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    /// <summary>给托盘菜单用的极简 ICommand。</summary>
    private sealed class RelayCommand : System.Windows.Input.ICommand
    {
        private readonly Action _action;

        public RelayCommand(Action action) => _action = action;

        public event EventHandler? CanExecuteChanged
        {
            add { }
            remove { }
        }

        public bool CanExecute(object? parameter) => true;

        public void Execute(object? parameter) => _action();
    }

    private void CenterOnScreen()
    {
        var display = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        var area = display.WorkArea;
        AppWindow.Move(new PointInt32(
            area.X + Math.Max(0, (area.Width - 1340) / 2),
            area.Y + Math.Max(0, (area.Height - 880) / 2)));
    }

    private async void OnRootLoaded(object sender, RoutedEventArgs e)
    {
        ApplyTheme();

        if (AppServices.StartupError is { } startupError)
        {
            ContentFrame.Content = new ScrollViewer
            {
                Padding = new Thickness(32),
                Content = new TextBlock
                {
                    Text = "初始化失败：" + startupError +
                           "\n\n可通过环境变量 MAILHUB_DATA_DIR 指定一个可写的数据目录后重启。",
                    TextWrapping = TextWrapping.Wrap,
                    IsTextSelectionEnabled = true
                }
            };
            return;
        }

        await RefreshAccountMenuAsync();
        StartAutoSync();

        if (Nav.MenuItems.Count > 2 && Nav.MenuItems[0] is NavigationViewItem first)
        {
            Nav.SelectedItem = first;
            ContentFrame.Navigate(typeof(Views.InboxPage), "all");
        }
    }

    public void ApplyTheme()
    {
        RootGrid.RequestedTheme = AppServices.Settings.Theme switch
        {
            "light" => ElementTheme.Light,
            "dark" => ElementTheme.Dark,
            _ => ElementTheme.Default
        };
    }

    public void StartAutoSync()
    {
        _autoSyncTimer?.Stop();
        _autoSyncTimer = null;

        var minutes = AppServices.Settings.SyncIntervalMinutes;
        if (minutes <= 0) return;

        _autoSyncTimer = DispatcherQueue.CreateTimer();
        _autoSyncTimer.Interval = TimeSpan.FromMinutes(minutes);
        _autoSyncTimer.IsRepeating = true;
        _autoSyncTimer.Tick += async (_, _) =>
        {
            if (AppServices.Sync.IsRunning) return;
            await AppServices.Sync.SyncAllAsync();
        };
        _autoSyncTimer.Start();
    }

    private async Task RefreshAccountMenuAsync()
    {
        var accounts = await AppServices.Db.GetAccountsAsync();
        await AppServices.RefreshUnreadCountsAsync(accounts);
        AppServices.Post(() =>
        {
            RebuildAccountMenu(accounts);
            UpdateTrayTip(accounts);
        });
    }

    private void UpdateTrayTip(IReadOnlyList<MailAccount> accounts)
    {
        try
        {
            if (_tray is null) return;
            var unread = accounts.Sum(a => a.UnreadCount);
            _tray.UpdateTooltip(unread > 0
                ? $"MailHub · {accounts.Count} 个账号 · 未读 {unread} 封"
                : $"MailHub · {accounts.Count} 个账号 · 无未读");
        }
        catch (Exception ex)
        {
            AppLog.Error("更新托盘提示失败", ex);
        }
    }

    private void RebuildAccountMenu(IReadOnlyList<MailAccount> accounts)
    {
        _suppressSelectionChanged = true;
        try
        {
            var selectedTag = (Nav.SelectedItem as NavigationViewItem)?.Tag as string;

            foreach (var item in _accountMenuItems) Nav.MenuItems.Remove(item);
            _accountMenuItems.Clear();

            if (accounts.Count > 0)
            {
                var header = new NavigationViewItemHeader { Content = "邮箱账号" };
                Nav.MenuItems.Add(header);
                _accountMenuItems.Add(header);

                foreach (var account in accounts)
                {
                    var navItem = new NavigationViewItem
                    {
                        Tag = $"account:{account.Id}",
                        Icon = new FontIcon { Glyph = "\uE715" },
                        Content = BuildAccountMenuContent(account)
                    };
                    Nav.MenuItems.Add(navItem);
                    _accountMenuItems.Add(navItem);
                }
            }

            if (!string.IsNullOrEmpty(selectedTag))
            {
                var match = Nav.MenuItems.OfType<NavigationViewItem>()
                    .FirstOrDefault(i => (i.Tag as string) == selectedTag);
                if (match is not null) Nav.SelectedItem = match;
            }
        }
        finally
        {
            _suppressSelectionChanged = false;
        }
    }

    private static UIElement BuildAccountMenuContent(MailAccount account)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        panel.Children.Add(new TextBlock
        {
            Text = account.Title,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        });

        if (account.UnreadCount > 0)
        {
            panel.Children.Add(new Border
            {
                Background = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"],
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(6, 0, 6, 1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = account.UnreadCount > 99 ? "99+" : account.UnreadCount.ToString(),
                    FontSize = 11,
                    Foreground = (Brush)Application.Current.Resources["TextOnAccentFillColorPrimaryBrush"]
                }
            });
        }

        return panel;
    }

    private void Nav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (_suppressSelectionChanged) return;

        if (args.IsSettingsSelected)
        {
            if (ContentFrame.CurrentSourcePageType != typeof(Views.SettingsPage))
                ContentFrame.Navigate(typeof(Views.SettingsPage));
            return;
        }

        if (args.SelectedItem is not NavigationViewItem item || item.Tag is not string tag) return;

        if (tag == "accounts")
        {
            if (ContentFrame.CurrentSourcePageType != typeof(Views.AccountsPage))
                ContentFrame.Navigate(typeof(Views.AccountsPage));
            return;
        }

        ContentFrame.Navigate(typeof(Views.InboxPage), tag);
    }
}
