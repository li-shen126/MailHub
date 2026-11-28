using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MailHub.Models;
using MailHub.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace MailHub.Views;

public sealed partial class AccountsPage : Page
{
    private List<MailAccount> _accounts = new();

    public AccountsPage()
    {
        InitializeComponent();
        AppServices.AccountsChanged += OnAccountsChanged;
        AppServices.Sync.Started += OnSyncStateChanged;
        AppServices.Sync.Finished += OnSyncFinished;
        Unloaded += OnUnloaded;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        AppServices.AccountsChanged -= OnAccountsChanged;
        AppServices.Sync.Started -= OnSyncStateChanged;
        AppServices.Sync.Finished -= OnSyncFinished;
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await ReloadAsync();
    }

    private async Task ReloadAsync()
    {
        _accounts = await AppServices.Db.GetAccountsAsync();
        await AppServices.RefreshUnreadCountsAsync(_accounts);
        AccountList.ItemsSource = null;
        AccountList.ItemsSource = _accounts;
        EmptyState.Visibility = _accounts.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var unread = _accounts.Sum(a => a.UnreadCount);
        var broken = _accounts.Count(a => !string.IsNullOrEmpty(a.LastError));
        SummaryText.Text = _accounts.Count == 0
            ? "尚未添加账号"
            : $"共 {_accounts.Count} 个账号 · 合计未读 {unread}" + (broken > 0 ? $" · {broken} 个需要处理" : string.Empty);
    }

    private void OnAccountsChanged(object? sender, EventArgs e) => AppServices.Post(async () => await ReloadAsync());

    private void OnSyncStateChanged(object? sender, EventArgs e) => AppServices.Post(() =>
    {
        SyncAllButton.IsEnabled = false;
    });

    private void OnSyncFinished(object? sender, SyncSummary summary) => AppServices.Post(async () =>
    {
        SyncAllButton.IsEnabled = true;
        await ReloadAsync();
    });

    private async void SyncAll_Click(object sender, RoutedEventArgs e)
    {
        if (_accounts.Count == 0) return;
        await AppServices.Sync.SyncAllAsync();
    }

    private async void SyncOne_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not MailAccount account) return;
        await AppServices.Sync.SyncOneAsync(account);
    }

    private async void Add_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new AccountDialog { XamlRoot = XamlRoot };
        await dialog.ShowAsync();
        if (dialog.SavedAccount is not { } added) return;

        await ReloadAsync();
        AppServices.Post(() => AppServices.RaiseAccountsChanged());

        // 新账号立刻同步一次，方便马上看到邮件
        await AppServices.Sync.SyncOneAsync(added);
    }

    private async void Edit_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not MailAccount account) return;
        var dialog = new AccountDialog(account) { XamlRoot = XamlRoot };
        await dialog.ShowAsync();
        if (dialog.SavedAccount is null) return;

        await ReloadAsync();
        AppServices.Post(() => AppServices.RaiseAccountsChanged());
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not MailAccount account) return;

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "删除账号？",
            Content = $"将从本地移除「{account.Email}」及其缓存的邮件与密码，邮箱服务器上的邮件不受影响。",
            PrimaryButtonText = "删除",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        await AppServices.Db.DeleteAccountAsync(account.Id);
        AppLog.Info("已删除账号 " + account.Email);
        await ReloadAsync();
        AppServices.Post(() =>
        {
            AppServices.RaiseAccountsChanged();
            AppServices.RaiseMessagesChanged();
        });
    }
}
