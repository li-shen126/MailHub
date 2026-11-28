using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MailHub.Models;
using MailHub.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Windows.Storage;
using Windows.System;

namespace MailHub.Views;

public sealed partial class InboxPage : Page
{
    private MailListKind _kind = MailListKind.All;
    private int _accountId;
    private string? _search;
    private MailMessageItem? _current;
    private List<MailAccount> _accounts = new();
    private bool _suppressSelection;
    private bool _loaded;

    public InboxPage()
    {
        InitializeComponent();
        AppServices.MessagesChanged += OnMessagesChanged;
        AppServices.Sync.Started += OnSyncStarted;
        AppServices.Sync.Finished += OnSyncFinished;
        Unloaded += OnUnloaded;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        AppServices.MessagesChanged -= OnMessagesChanged;
        AppServices.Sync.Started -= OnSyncStarted;
        AppServices.Sync.Finished -= OnSyncFinished;
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ParseTag(e.Parameter as string);
        await ReloadAsync(false);
        _loaded = true;
    }

    private void ParseTag(string? tag)
    {
        _kind = MailListKind.All;
        _accountId = 0;
        TitleText.Text = "统一收件箱";
        EmptyHint.Text = "点击右上角「同步」从账号拉取邮件";

        switch (tag)
        {
            case null:
            case "":
            case "all":
                _kind = MailListKind.All;
                TitleText.Text = "统一收件箱";
                break;
            case "unread":
                _kind = MailListKind.Unread;
                TitleText.Text = "未读邮件";
                EmptyHint.Text = "没有未读邮件，真棒 🎉";
                break;
            case "starred":
                _kind = MailListKind.Starred;
                TitleText.Text = "星标邮件";
                EmptyHint.Text = "还没有星标邮件，可在阅读时点「星标」";
                break;
            case "junk":
                _kind = MailListKind.Junk;
                TitleText.Text = "垃圾邮件";
                EmptyHint.Text = "这里没有垃圾邮件；可在阅读时点「标记垃圾」把可疑邮件移进来";
                break;
            default:
                if (tag.StartsWith("account:", StringComparison.Ordinal)
                    && int.TryParse(tag.Substring("account:".Length), out var id))
                {
                    _kind = MailListKind.Account;
                    _accountId = id;
                }
                break;
        }
    }

    private MailFilter BuildFilter() => new()
    {
        Kind = _kind,
        AccountId = _accountId,
        Search = string.IsNullOrWhiteSpace(_search) ? null : _search!.Trim(),
    };

    private async Task ReloadAsync(bool keepSelection)
    {
        var keepId = keepSelection ? _current?.Id : null;

        _accounts = await AppServices.Db.GetAccountsAsync();
        if (_kind == MailListKind.Account)
        {
            var acc = _accounts.FirstOrDefault(a => a.Id == _accountId);
            if (acc is not null) TitleText.Text = acc.Title;
        }

        var messages = await AppServices.Db.QueryMessagesAsync(BuildFilter());

        _suppressSelection = true;
        MailList.ItemsSource = messages;
        if (keepId is long id)
        {
            var again = messages.FirstOrDefault(m => m.Id == id);
            if (again is not null) MailList.SelectedItem = again;
        }
        _suppressSelection = false;

        ListEmpty.Visibility = messages.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        if (_kind == MailListKind.Account)
        {
            var acc = _accounts.FirstOrDefault(a => a.Id == _accountId);
            var unread = messages.Count(m => !m.IsRead);
            SubtitleText.Text = acc is null
                ? "账号不存在"
                : $"{messages.Count} 封 · 未读 {unread} · " + (acc.LastSyncAt is null ? "尚未同步" : $"上次同步 {acc.LastSyncAt.Value.ToLocalTime():MM-dd HH:mm}");
        }
        else
        {
            var unread = messages.Count(m => !m.IsRead);
            var accountsWithError = _accounts.Count(a => !string.IsNullOrEmpty(a.LastError));
            if (_kind == MailListKind.Junk)
            {
                SubtitleText.Text = $"{_accounts.Count} 个账号 · 垃圾邮件 {messages.Count} 封 · 未读 {unread}";
            }
            else
            {
                SubtitleText.Text = $"{_accounts.Count} 个账号 · 显示 {messages.Count} 封 · 未读 {unread}"
                    + (accountsWithError > 0 ? $" · {accountsWithError} 个账号异常" : string.Empty);
            }
        }
    }

    private void OnMessagesChanged(object? sender, EventArgs e)
    {
        AppServices.Post(async () =>
        {
            if (_loaded) await ReloadAsync(true);
        });
    }

    private void OnSyncStarted(object? sender, EventArgs e)
    {
        if (DispatcherQueue is null) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            RefreshButton.IsEnabled = false;
            RefreshButton.Content = new ProgressRing { IsActive = true, Width = 16, Height = 16 };
        });
    }

    private void OnSyncFinished(object? sender, SyncSummary summary)
    {
        if (DispatcherQueue is null) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            RefreshButton.IsEnabled = true;
            RefreshButton.Content = BuildRefreshContent();
        });
    }

    private static UIElement BuildRefreshContent()
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        panel.Children.Add(new FontIcon { Glyph = "\uE72C", FontSize = 14 });
        panel.Children.Add(new TextBlock { Text = "同步" });
        return panel;
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (!_accounts.Any())
        {
            await ShowInfoAsync("还没有添加账号", "先到「账户管理」添加一个邮箱账号，再回来同步。");
            return;
        }
        await AppServices.Sync.SyncAllAsync();
    }

    private async void MailList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelection) return;
        if (MailList.SelectedItem is MailMessageItem item) await ShowMessageAsync(item);
    }

    private async Task ShowMessageAsync(MailMessageItem item)
    {
        _current = item;
        ReadingEmpty.Visibility = Visibility.Collapsed;
        ReadingDetail.Visibility = Visibility.Visible;

        SubjectText.Text = item.DisplaySubject;
        FromText.Text = string.IsNullOrWhiteSpace(item.FromName)
            ? item.FromAddress
            : $"{item.FromName}  <{item.FromAddress}>";
        ToText.Text = "收件人：" + item.RecipientsText;
        DateText.Text = item.DateFullText;
        AvatarText.Text = BuildInitials(item.FromName, item.FromAddress);
        AvatarBadge.Background = ParseBrush(item.AccountColor);
        StarButton.Content = item.IsStarred ? "★ 已星标" : "☆ 星标";
        ReadButton.Content = item.IsRead ? "标为未读" : "标为已读";
        JunkButton.Content = item.JunkLabel;
        BodyText.Text = item.HasBody ? item.PlainBody : "正在从服务器加载正文…";

        if (!item.HasBody)
        {
            var ok = await LoadBodyAsync(item);
            if (ok && ReferenceEquals(_current, item)) BodyText.Text = item.PlainBody;
        }

        if (AppServices.Settings.MarkReadOnOpen && !item.IsRead)
        {
            item.IsRead = true;
            await AppServices.Db.SetReadAsync(item.Id, true);
            ReadButton.Content = "标为未读";
            // 让左侧列表的未读圆点、副标题的未读计数、导航栏徽标同步刷新
            await ReloadAsync(true);
            AppServices.RaiseAccountsChanged();
        }
    }

    private async Task<bool> LoadBodyAsync(MailMessageItem item)
    {
        var account = _accounts.FirstOrDefault(a => a.Id == item.AccountId);
        if (account is null)
        {
            BodyText.Text = "这封邮件所属的账号已被删除。";
            return false;
        }

        BodyLoading.IsActive = true;
        try
        {
            var password = await AppServices.GetPasswordAsync(account);
            var (text, html) = await AppServices.Imap.DownloadBodyAsync(account, password, item.Uid);
            var plain = string.IsNullOrWhiteSpace(text) ? HtmlText.Strip(html) : text;
            var snippet = HtmlText.Snippet(plain ?? string.Empty);
            await AppServices.Db.SetBodyAsync(item.Id, text, html, snippet);
            item.BodyText = text;
            item.BodyHtml = html;
            if (!string.IsNullOrWhiteSpace(snippet)) item.Snippet = snippet;
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error($"加载正文失败 uid={item.Uid} account={account.Email}", ex);
            BodyText.Text = "正文加载失败：" + ex.Message +
                            "\n\n可点击「原始邮件」用浏览器查看服务器上的这一封。";
            return false;
        }
        finally
        {
            BodyLoading.IsActive = false;
        }
    }

    private async void Star_Click(object sender, RoutedEventArgs e)
    {
        if (_current is null) return;
        _current.IsStarred = !_current.IsStarred;
        await AppServices.Db.SetStarredAsync(_current.Id, _current.IsStarred);
        StarButton.Content = _current.IsStarred ? "★ 已星标" : "☆ 星标";
        if (_kind == MailListKind.Starred) await ReloadAsync(false);
    }

    private async void ToggleRead_Click(object sender, RoutedEventArgs e)
    {
        if (_current is null) return;
        _current.IsRead = !_current.IsRead;
        await AppServices.Db.SetReadAsync(_current.Id, _current.IsRead);
        ReadButton.Content = _current.IsRead ? "标为未读" : "标为已读";
        if (_kind == MailListKind.Unread && _current.IsRead) await ReloadAsync(false);
        else await ReloadAsync(true);
        AppServices.RaiseAccountsChanged();
    }

    private async void Junk_Click(object sender, RoutedEventArgs e)
    {
        if (_current is null) return;
        _current.IsJunk = !_current.IsJunk;
        await AppServices.Db.SetJunkAsync(_current.Id, _current.IsJunk);
        JunkButton.Content = _current.JunkLabel;
        AppLog.Info($"邮件 {_current.Id} 垃圾标记 = {_current.IsJunk}");
        await ReloadAsync(true);

        // 若当前视图已经不含这封邮件（比如在收件箱里标了垃圾），清空阅读区
        if (!((IEnumerable<MailMessageItem>?)MailList.ItemsSource)!.Any(m => m.Id == _current.Id))
        {
            _current = null;
            ReadingDetail.Visibility = Visibility.Collapsed;
            ReadingEmpty.Visibility = Visibility.Visible;
        }

        AppServices.RaiseAccountsChanged();
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_current is null) return;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "从本地删除？",
            Content = "只会删除本地缓存，不会影响邮箱服务器上的邮件。",
            PrimaryButtonText = "删除",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        await AppServices.Db.DeleteMessageAsync(_current.Id);
        _current = null;
        ReadingDetail.Visibility = Visibility.Collapsed;
        ReadingEmpty.Visibility = Visibility.Visible;
        await ReloadAsync(false);
        AppServices.Post(() => AppServices.RaiseAccountsChanged());
    }

    private async void Reply_Click(object sender, RoutedEventArgs e)
    {
        if (_current is null) return;
        var accounts = await AppServices.Db.GetAccountsAsync();
        var account = accounts.FirstOrDefault(a => a.Id == _current.AccountId) ?? accounts.FirstOrDefault();
        if (account is null)
        {
            await ShowInfoAsync("还没有可用账号", "请先在「账户管理」中添加账号。");
            return;
        }

        var quoted = _current.PlainBody ?? string.Empty;
        if (quoted.Length > 4000) quoted = quoted.Substring(0, 4000) + "\n…";
        var dialog = new ComposeDialog(accounts, account,
            _current.FromAddress,
            _current.Subject.StartsWith("Re:", StringComparison.OrdinalIgnoreCase) ? _current.Subject : "Re: " + _current.DisplaySubject,
            $"\n\n------ 原文 {_current.DateFullText} · {_current.DisplayFrom} ------\n{quoted}")
        { XamlRoot = XamlRoot };
        await dialog.ShowAsync();
    }

    private async void Compose_Click(object sender, RoutedEventArgs e)
    {
        var accounts = await AppServices.Db.GetAccountsAsync();
        if (!accounts.Any())
        {
            await ShowInfoAsync("还没有可用账号", "请先在「账户管理」中添加账号。");
            return;
        }
        var dialog = new ComposeDialog(accounts, accounts[0]) { XamlRoot = XamlRoot };
        await dialog.ShowAsync();
    }

    private async void OpenRaw_Click(object sender, RoutedEventArgs e)
    {
        if (_current is null) return;
        try
        {
            var dir = System.IO.Path.Combine(AppServices.CacheDirectory, "raw");
            System.IO.Directory.CreateDirectory(dir);
            var file = System.IO.Path.Combine(dir, $"mail-{_current.Id}.txt");
            var content = string.Join(Environment.NewLine, new[]
            {
                "From: " + (_current.FromName is null ? _current.FromAddress : $"{_current.FromName} <{_current.FromAddress}>"),
                "To: " + _current.ToAddresses,
                "Cc: " + _current.CcAddresses,
                "Subject: " + _current.Subject,
                "Date: " + _current.DateFullText,
                "Account: " + _current.AccountEmail,
                "Uid: " + _current.Uid,
                "",
                _current.PlainBody ?? "(无正文)",
            });
            await System.IO.File.WriteAllTextAsync(file, content);
            var storageFile = await StorageFile.GetFileFromPathAsync(file);
            await Launcher.LaunchFileAsync(storageFile);
        }
        catch (Exception ex)
        {
            AppLog.Error("打开原始邮件失败", ex);
            await ShowInfoAsync("打开失败", ex.Message);
        }
    }

    private async void Search_Submitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        _search = string.IsNullOrWhiteSpace(args.QueryText) ? null : args.QueryText;
        await ReloadAsync(false);
    }

    private async Task ShowInfoAsync(string title, string content)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = title,
            Content = content,
            CloseButtonText = "知道了",
        };
        await dialog.ShowAsync();
    }

    private static string BuildInitials(string? name, string address)
    {
        if (!string.IsNullOrWhiteSpace(name))
        {
            var trimmed = name.Trim();
            if (trimmed.Length >= 2) return trimmed.Substring(0, 2).ToUpperInvariant();
            return trimmed.ToUpperInvariant();
        }
        var local = address.Split('@')[0];
        return local.Length >= 2 ? local.Substring(0, 2).ToUpperInvariant() : local.ToUpperInvariant();
    }

    private static Microsoft.UI.Xaml.Media.Brush ParseBrush(string? color)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(color) && color!.StartsWith('#'))
            {
                var hex = color.Substring(1);
                byte a = 255, r, g, b;
                if (hex.Length == 6)
                {
                    r = Convert.ToByte(hex.Substring(0, 2), 16);
                    g = Convert.ToByte(hex.Substring(2, 2), 16);
                    b = Convert.ToByte(hex.Substring(4, 2), 16);
                }
                else if (hex.Length == 8)
                {
                    a = Convert.ToByte(hex.Substring(0, 2), 16);
                    r = Convert.ToByte(hex.Substring(2, 2), 16);
                    g = Convert.ToByte(hex.Substring(4, 2), 16);
                    b = Convert.ToByte(hex.Substring(6, 2), 16);
                }
                else return (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];
                return new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(a, r, g, b));
            }
        }
        catch
        {
            // 忽略非法颜色，回退到强调色
        }
        return (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];
    }
}
