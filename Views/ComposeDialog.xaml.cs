using System;
using System.Collections.Generic;
using System.Linq;
using MailHub.Models;
using MailHub.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MailHub.Views;

public sealed partial class ComposeDialog : ContentDialog
{
    private readonly List<MailAccount> _accounts;
    private bool _sending;

    public ComposeDialog(List<MailAccount> accounts, MailAccount selected,
        string to = "", string subject = "", string body = "")
    {
        InitializeComponent();
        _accounts = accounts;

        AccountCombo.ItemsSource = _accounts;
        AccountCombo.SelectedItem = _accounts.FirstOrDefault(a => a.Id == selected.Id) ?? _accounts.FirstOrDefault();
        ToBox.Text = to;
        SubjectBox.Text = subject;
        BodyBox.Text = body;

        PrimaryButtonClick += OnSend;
        Opened += (_, _) => ToBox.Focus(FocusState.Programmatic);
    }

    private async void OnSend(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (_sending)
        {
            args.Cancel = true;
            return;
        }

        var deferral = args.GetDeferral();
        args.Cancel = true; // 发送成功后再手动关闭
        _sending = true;
        ErrorBar.IsOpen = false;
        SendProgress.Visibility = Visibility.Visible;
        IsPrimaryButtonEnabled = false;

        try
        {
            var account = AccountCombo.SelectedItem as MailAccount;
            if (account is null) throw new InvalidOperationException("请选择发件账号。");

            var to = ToBox.Text?.Trim() ?? string.Empty;
            if (to.Length == 0) throw new InvalidOperationException("请填写收件人。");

            var draft = new MailDraft
            {
                To = to,
                Cc = CcBox.Text?.Trim() ?? string.Empty,
                Subject = SubjectBox.Text?.Trim() ?? string.Empty,
                Body = BodyBox.Text ?? string.Empty,
                IsHtml = HtmlCheck.IsChecked == true,
            };

            var password = await AppServices.GetPasswordAsync(account);
            await AppServices.Smtp.SendAsync(account, password, draft);
            AppLog.Info($"已发送邮件 account={account.Email} to={to}");

            Hide();
        }
        catch (Exception ex)
        {
            AppLog.Error("发送邮件失败", ex);
            ErrorBar.Title = "发送失败";
            ErrorBar.Message = ex.Message;
            ErrorBar.IsOpen = true;
            args.Cancel = true;
        }
        finally
        {
            _sending = false;
            SendProgress.Visibility = Visibility.Collapsed;
            IsPrimaryButtonEnabled = true;
            deferral.Complete();
        }
    }
}
