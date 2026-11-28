namespace MailHub.Models;

/// <summary>应用级设置，持久化在 settings 表中。</summary>
public sealed class AppSettings : ObservableObject
{
    private int _syncIntervalMinutes = 5;
    private int _fetchLimit = 80;
    private bool _cacheBodies = true;
    private bool _markReadOnOpen = true;
    private string _theme = "system";
    private bool _notifyOnNewMail = true;
    private bool _startWithWindows;
    private bool _closeToTray = true;

    /// <summary>自动同步间隔（分钟），0 表示不自动同步。</summary>
    public int SyncIntervalMinutes { get => _syncIntervalMinutes; set => SetProperty(ref _syncIntervalMinutes, value); }

    /// <summary>每个账号每次同步拉取的最近邮件数量。</summary>
    public int FetchLimit { get => _fetchLimit; set => SetProperty(ref _fetchLimit, value); }

    /// <summary>同步时是否顺带缓存邮件正文（离线可读，流量更大）。</summary>
    public bool CacheBodies { get => _cacheBodies; set => SetProperty(ref _cacheBodies, value); }

    /// <summary>打开邮件时是否自动标记为已读。</summary>
    public bool MarkReadOnOpen { get => _markReadOnOpen; set => SetProperty(ref _markReadOnOpen, value); }

    /// <summary>light / dark / system</summary>
    public string Theme { get => _theme; set => SetProperty(ref _theme, value); }

    /// <summary>同步发现新邮件时是否弹 WinUI 风格通知。</summary>
    public bool NotifyOnNewMail { get => _notifyOnNewMail; set => SetProperty(ref _notifyOnNewMail, value); }

    /// <summary>是否随 Windows 启动（写 HKCU Run 键）。</summary>
    public bool StartWithWindows { get => _startWithWindows; set => SetProperty(ref _startWithWindows, value); }

    /// <summary>点关闭按钮时收起到托盘（关掉则直接退出）。</summary>
    public bool CloseToTray { get => _closeToTray; set => SetProperty(ref _closeToTray, value); }

    public AppSettings Clone() => (AppSettings)MemberwiseClone();
}
