using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MailHub.Models;
using MailHub.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace MailHub.Views;

public sealed partial class AccountDialog : ContentDialog
{
    private readonly MailAccount? _editing;
    private bool _saving;
    private bool _warned;
    private bool _applyingPreset;

    // OAuth2：登录拿到的 refresh_token（点保存时写进 secret 列）
    private string? _oauthRefreshToken;
    private CancellationTokenSource? _oauthCts;
    private string _oauthUri = string.Empty;

    /// <summary>保存成功后不为 null，调用方可据此判断是否需要刷新。</summary>
    public MailAccount? SavedAccount { get; private set; }

    private static readonly string[] Palette =
    {
        "#0078D4", "#107C10", "#D13438", "#8764B8", "#C239B3", "#CA5010", "#498205", "#005B70"
    };

    public AccountDialog(MailAccount? editing = null)
    {
        InitializeComponent();
        _editing = editing;

        ProviderCombo.ItemsSource = ProviderPreset.All;
        ProviderCombo.SelectedItem = ProviderPreset.Find(editing?.Provider ?? "outlook");
        if (editing is null) ProviderCombo.SelectedIndex = 0;

        _applyingPreset = true;
        OAuthAppCombo.ItemsSource = OAuthService.Apps;
        OAuthAppCombo.SelectedIndex = 0;
        OAuthTenantCombo.SelectedIndex = 0;
        _applyingPreset = false;
        UpdateOAuthAppNote();

        // 邮箱后缀会影响「个人账户」的提示，边输边更新
        EmailBox.TextChanged += (_, _) => UpdateOAuthAppNote();

        if (editing is not null)
        {
            Title = "编辑账号";
            EmailBox.Text = editing.Email;
            NameBox.Text = editing.DisplayName;
            ImapHostBox.Text = editing.ImapHost;
            ImapPortBox.Text = editing.ImapPort.ToString();
            ImapSecurityCombo.SelectedIndex = SecurityIndex(editing.ImapSecurity);
            SmtpHostBox.Text = editing.SmtpHost;
            SmtpPortBox.Text = editing.SmtpPort.ToString();
            SmtpSecurityCombo.SelectedIndex = SecurityIndex(editing.SmtpSecurity);
            UserBox.Text = editing.UserName;
            PasswordBox.PlaceholderText = "留空表示不修改已保存的密码";
            VerifyCheck.IsChecked = false;
            if (editing.IsOAuth)
                OAuthStatusText.Text = "这个账号已授权过，重新登录可以刷新授权。";
        }

        // 回填授权相关选项（放在最后，避免 SelectionChanged 覆盖用户已有值）
        _applyingPreset = true;
        OAuthTenantCombo.SelectedIndex = TenantIndex(_editing?.OAuthTenant);
        OAuthClientBox.Text = _editing?.OAuthClientId ?? string.Empty;
        var matchedApp = string.IsNullOrWhiteSpace(_editing?.OAuthClientId)
            ? OAuthService.Apps[0]
            : OAuthService.Apps.FirstOrDefault(a => string.Equals(a.Id, _editing.OAuthClientId, StringComparison.OrdinalIgnoreCase));
        if (matchedApp is not null) OAuthAppCombo.SelectedItem = matchedApp;
        _applyingPreset = false;
        UpdateOAuthAppNote();

        ApplyPreset(ProviderCombo.SelectedItem as ProviderPreset);
        UpdateAuthMode();
        PrimaryButtonClick += OnSave;
        Closed += (_, _) => CancelOAuth();
    }

    private static int SecurityIndex(string security) => security switch
    {
        "starttls" => 1,
        "none" => 2,
        _ => 0
    };

    private static string SecurityValue(int index) => index switch
    {
        1 => "starttls",
        2 => "none",
        _ => "ssl"
    };

    private void Provider_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_applyingPreset) return;
        ApplyPreset(ProviderCombo.SelectedItem as ProviderPreset);
        UpdateAuthMode();
    }

    private static int TenantIndex(string? tenant) => OAuthService.NormalizeTenant(tenant) switch
    {
        "consumers" => 1,
        "organizations" => 2,
        _ => 0
    };

    private static string TenantValue(int index) => index switch
    {
        1 => "consumers",
        2 => "organizations",
        _ => "common"
    };

    private void OAuthTenant_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_applyingPreset) return;
        UpdateOAuthAppNote();
    }

    private void OAuthApp_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_applyingPreset) return;
        if (OAuthAppCombo.SelectedItem is not OAuthApp app) return;

        // 选中内置应用时把它的 ID 与推荐租户填进去；用户仍可手改 ID 当自定义
        _applyingPreset = true;
        OAuthClientBox.Text = app.Id;
        OAuthTenantCombo.SelectedIndex = TenantIndex(app.Tenant);
        _applyingPreset = false;
        UpdateOAuthAppNote();
    }

    private void OAuthClient_Changed(object sender, TextChangedEventArgs e)
    {
        if (_applyingPreset) return;
        UpdateOAuthAppNote();
    }

    /// <summary>邮箱看着像个人 Microsoft 账户（outlook.com / hotmail / live / msn）。</summary>
    private bool LooksPersonalEmail()
    {
        var email = (EmailBox.Text ?? string.Empty).Trim().ToLowerInvariant();
        return email.EndsWith("@outlook.com", StringComparison.Ordinal)
            || email.EndsWith("@hotmail.com", StringComparison.Ordinal)
            || email.EndsWith("@live.com", StringComparison.Ordinal)
            || email.EndsWith("@msn.com", StringComparison.Ordinal)
            || email.EndsWith("@outlook.jp", StringComparison.Ordinal);
    }

    /// <summary>当前是不是「个人账户 + 微软第一方应用」这种必挂的组合。</summary>
    private bool NeedsOwnApp()
    {
        var clientId = EffectiveClientId();
        if (!OAuthService.IsFirstParty(clientId)) return false;
        var tenant = TenantValue(OAuthTenantCombo.SelectedIndex);
        return tenant == "consumers" || (tenant == "common" && LooksPersonalEmail());
    }

    /// <summary>框里没填就是内置默认那个（第一方）。</summary>
    private string EffectiveClientId()
    {
        var typed = OAuthClientBox.Text?.Trim() ?? string.Empty;
        return typed.Length == 0 ? OAuthService.DefaultClientId : typed;
    }

    private void UpdateOAuthAppNote()
    {
        var app = OAuthAppCombo.SelectedItem as OAuthApp;
        var tenant = TenantValue(OAuthTenantCombo.SelectedIndex);
        var custom = !OAuthService.IsFirstParty(EffectiveClientId());
        var needsOwn = NeedsOwnApp();
        var parts = new List<string>();

        if (custom)
            parts.Add("使用你自己的应用 ID。");
        else if (needsOwn)
            parts.Add("个人账户要用自己注册的应用 ID。");
        else if (app is not null)
            parts.Add(app.Note);

        parts.Add(OAuthService.DescribeTenant(tenant) + "。");
        OAuthAppNoteText.Text = string.Join(" ", parts);

        OAuthFirstPartyBar.IsOpen = needsOwn;
        if (needsOwn)
            OAuthFirstPartyBar.Message = "个人 outlook.com 进不了 Entra 后台（需要工作/学校账号或 Azure 订阅）。有的话：点「注册应用」→ 账户类型选「任何组织目录中的账户和个人 Microsoft 账户」→ 复制客户端 ID 填上面；没有就用下面的转发 / Gmail 代收。";
    }

    private void ApplyPreset(ProviderPreset? preset)
    {
        if (preset is null) return;
        _applyingPreset = true;
        ImapHostBox.Text = preset.ImapHost;
        ImapPortBox.Text = preset.ImapPort.ToString();
        ImapSecurityCombo.SelectedIndex = SecurityIndex(preset.ImapSecurity);
        SmtpHostBox.Text = preset.SmtpHost;
        SmtpPortBox.Text = preset.SmtpPort.ToString();
        SmtpSecurityCombo.SelectedIndex = SecurityIndex(preset.SmtpSecurity);
        HintText.Text = preset.Hint;
        _applyingPreset = false;
    }

    private static bool IsMicrosoftPreset(ProviderPreset? preset) =>
        preset is not null && (preset.Key == "outlook" || preset.Key == "microsoft365");

    /// <summary>Outlook 只能授权登录，其它服务商走密码 / 授权码。</summary>
    private void UpdateAuthMode()
    {
        var microsoft = IsMicrosoftPreset(ProviderCombo.SelectedItem as ProviderPreset);
        OAuthPanel.Visibility = microsoft ? Visibility.Visible : Visibility.Collapsed;
        PasswordPanel.Visibility = microsoft ? Visibility.Collapsed : Visibility.Visible;
        VerifyCheck.Visibility = microsoft ? Visibility.Collapsed : Visibility.Visible;
        if (microsoft && _oauthRefreshToken is null && OAuthStatusText.Text.Length == 0)
            OAuthStatusText.Text = string.Empty;
    }

    private async void OAuthLogin_Click(object sender, RoutedEventArgs e)
    {
        if (_oauthCts is not null) return;

        var email = EmailBox.Text?.Trim() ?? string.Empty;
        if (email.Length == 0 || !email.Contains('@'))
        {
            OAuthErrorBar.Title = "先填邮箱地址";
            OAuthErrorBar.Message = "在上面的「邮箱地址」里填完整的 Microsoft 账号，例如 name@outlook.com。";
            OAuthErrorBar.IsOpen = true;
            return;
        }

        OAuthErrorBar.IsOpen = false;
        _oauthCts = new CancellationTokenSource();
        var ct = _oauthCts.Token;
        var clientId = OAuthClientBox.Text?.Trim() ?? string.Empty;
        var tenant = TenantValue(OAuthTenantCombo.SelectedIndex);

        OAuthLoginButton.IsEnabled = false;
        OAuthCancelButton.Visibility = Visibility.Visible;
        OAuthCodeCard.Visibility = Visibility.Collapsed;
        OAuthStatusText.Text = "正在向 Microsoft 申请授权码…";

        try
        {
            var session = await OAuthService.StartDeviceCodeAsync(clientId, tenant, ct);
            _oauthUri = session.VerificationUri;
            OAuthUriText.Text = session.VerificationUri;
            OAuthCodeText.Text = session.UserCode;
            OAuthCodeCard.Visibility = Visibility.Visible;
            OAuthStatusText.Text = "等待你在浏览器里完成登录…（这个窗口先别关）";

            try
            {
                await Windows.System.Launcher.LaunchUriAsync(new Uri(session.VerificationUri));
            }
            catch (Exception ex)
            {
                AppLog.Info("打开浏览器失败，请手动复制地址：" + ex.Message);
            }

            var token = await OAuthService.WaitForTokenAsync(session, clientId, tenant, ct);
            _oauthRefreshToken = token.RefreshToken;
            OAuthService.Invalidate(email);
            OAuthStatusText.Text = "授权成功，点下面的「保存」即可。";
            OAuthCodeCard.Visibility = Visibility.Collapsed;
            OAuthLoginButton.Content = "重新登录";
            AppLog.Info("Microsoft 账号授权成功：" + email);
        }
        catch (OperationCanceledException)
        {
            OAuthStatusText.Text = "已停止等待授权。";
        }
        catch (Exception ex)
        {
            AppLog.Error("Microsoft 账号授权失败", ex);
            // 错误就地显示在授权区里，不用滚到对话框底部去找
            OAuthErrorBar.Title = "授权没完成";
            OAuthErrorBar.Message = ex.Message;
            OAuthErrorBar.IsOpen = true;
            OAuthStatusText.Text = "可以再点一次按钮重试。";
        }
        finally
        {
            _oauthCts?.Dispose();
            _oauthCts = null;
            OAuthLoginButton.IsEnabled = true;
            OAuthCancelButton.Visibility = Visibility.Collapsed;
        }
    }

    private void OAuthCancel_Click(object sender, RoutedEventArgs e)
    {
        CancelOAuth();
        OAuthStatusText.Text = "已停止等待授权。";
    }

    private void CancelOAuth()
    {
        try { _oauthCts?.Cancel(); } catch { /* ignore */ }
    }

    private async void OpenOAuthUri_Click(object sender, RoutedEventArgs e)
    {
        if (_oauthUri.Length == 0) return;
        try
        {
            await Windows.System.Launcher.LaunchUriAsync(new Uri(_oauthUri));
        }
        catch (Exception ex)
        {
            AppLog.Info("打开浏览器失败：" + ex.Message);
        }
    }

    private async void CopyOAuthCode_Click(object sender, RoutedEventArgs e)
    {
        var package = new DataPackage();
        package.SetText(OAuthCodeText.Text ?? string.Empty);
        Clipboard.SetContent(package);
        OAuthStatusText.Text = "代码已复制，粘贴到浏览器页面即可。";
    }

    // Entra 管理中心入口比 portal.azure.com 轻：不需要订阅、不弹「添加订阅」引导
    private const string EntraAppRegistrationUrl =
        "https://entra.microsoft.com/#view/Microsoft_AAD_RegisteredApps/CreateApplicationBlade";

    private const string PortalAppRegistrationUrl =
        "https://portal.azure.com/#view/Microsoft_AAD_RegisteredApps/CreateApplicationBlade";

    private async void OpenAzurePortal_Click(object sender, RoutedEventArgs e) =>
        await LaunchRegistrationAsync(EntraAppRegistrationUrl);

    private async void OpenAzurePortalFallback_Click(object sender, RoutedEventArgs e) =>
        await LaunchRegistrationAsync(PortalAppRegistrationUrl);

    private async Task LaunchRegistrationAsync(string url)
    {
        try
        {
            await Windows.System.Launcher.LaunchUriAsync(new Uri(url));
            OAuthStatusText.Text = "浏览器已打开应用注册页：名字随便填，「支持的账户类型」选「任何组织目录中的账户和个人 Microsoft 账户」，注册后复制应用程序(客户端) ID 填到上面。";
        }
        catch (Exception ex)
        {
            AppLog.Info("打开应用注册页失败：" + ex.Message);
            OAuthStatusText.Text = "打开浏览器失败，可以手动访问：" + url;
        }
    }

    private async void OnSave(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (_saving)
        {
            args.Cancel = true;
            return;
        }

        var deferral = args.GetDeferral();
        args.Cancel = true;
        _saving = true;
        ErrorBar.IsOpen = false;
        BusyBar.Visibility = Visibility.Visible;
        IsPrimaryButtonEnabled = false;

        try
        {
            var email = EmailBox.Text?.Trim() ?? string.Empty;
            if (email.Length == 0 || !email.Contains('@')) throw new InvalidOperationException("请输入有效的邮箱地址。");

            var preset = ProviderCombo.SelectedItem as ProviderPreset;
            var microsoft = IsMicrosoftPreset(preset);

            var password = PasswordBox.Password ?? string.Empty;
            if (!microsoft && _editing is null && password.Length == 0)
                throw new InvalidOperationException("请输入密码或客户端授权码。");

            var imapHost = ImapHostBox.Text?.Trim() ?? string.Empty;
            if (imapHost.Length == 0) throw new InvalidOperationException("请填写 IMAP 服务器地址。");

            // OAuth 账号：新账号必须先授权；老账号没重新授权时保留原有令牌
            if (microsoft && _oauthRefreshToken is null && (_editing is null || !_editing.IsOAuth))
            {
                throw new InvalidOperationException(
                    "Outlook 需要先完成 Microsoft 授权：点「用 Microsoft 账号登录」，登录后再保存。");
            }

            var model = _editing?.Clone() ?? new MailAccount();
            model.Email = email;
            model.DisplayName = string.IsNullOrWhiteSpace(NameBox.Text) ? email : NameBox.Text!.Trim();
            model.Provider = preset?.Key ?? "custom";
            model.ImapHost = imapHost;
            model.ImapPort = ParsePort(ImapPortBox.Text, 993);
            model.ImapSecurity = SecurityValue(ImapSecurityCombo.SelectedIndex);
            model.SmtpHost = SmtpHostBox.Text?.Trim() ?? string.Empty;
            model.SmtpPort = ParsePort(SmtpPortBox.Text, 465);
            model.SmtpSecurity = SecurityValue(SmtpSecurityCombo.SelectedIndex);
            model.UserName = UserBox.Text?.Trim() ?? string.Empty;
            model.Enabled = true;
            model.AuthKind = microsoft ? "oauth2" : "password";
            model.OAuthClientId = microsoft ? (OAuthClientBox.Text?.Trim() ?? string.Empty) : string.Empty;
            model.OAuthTenant = microsoft ? TenantValue(OAuthTenantCombo.SelectedIndex) : "common";
            if (string.IsNullOrWhiteSpace(model.Color)) model.Color = PickColor(email);

            // secret 列：密码账号存密码，OAuth 账号存 refresh_token
            var secretToSave = microsoft ? _oauthRefreshToken : password;

            if (!microsoft)
            {
                // 验证连接：新账号必须有密码；编辑时若没改密码，用已保存的
                var effectivePassword = password;
                if (effectivePassword.Length == 0 && _editing is not null)
                    effectivePassword = await AppServices.GetPasswordAsync(_editing);

                if (VerifyCheck.IsChecked == true && effectivePassword.Length > 0 && !_warned)
                {
                    try
                    {
                        var count = await AppServices.Imap.TestConnectionAsync(model, effectivePassword);
                        AppLog.Info($"IMAP 连接测试成功 {model.Email} inbox={count}");
                    }
                    catch (Exception testEx)
                    {
                        // 连接测试只是「先帮用户看一眼」，不阻止保存：
                        // 授权码没开、网络受限、服务商要求 OAuth2 都很常见，用户仍应能把账号存下来。
                        AppLog.Error("IMAP 连接测试失败，等待用户确认是否仍保存", testEx);
                        WarnBar.Title = "连接测试没通过，确认后仍可保存";
                        WarnBar.Message = ImapService.DescribeAuthFailure(testEx.Message) +
                            "\n\n点下面的「仍要保存」可以先把账号存下来，之后在账户卡片点「同步」重试；" +
                            "常见原因是用了网页登录密码而不是「授权码/应用专用密码」，或网页端没开 IMAP。";
                        WarnBar.IsOpen = true;
                        PrimaryButtonText = "仍要保存";
                        _warned = true;
                        return;
                    }
                }
            }

            if (_editing is null)
            {
                model.Id = await AppServices.Db.InsertAccountAsync(model, secretToSave);
            }
            else
            {
                await AppServices.Db.UpdateAccountAsync(model, string.IsNullOrEmpty(secretToSave) ? null : secretToSave);
            }

            OAuthService.Invalidate(email);
            SavedAccount = model;
            Hide();
        }
        catch (Exception ex)
        {
            AppLog.Error("保存账号失败", ex);
            // 关键信息放标题位，避免 InfoBar 在窄容器里把 Message 挤掉
            ErrorBar.Title = "保存失败：" + ex.Message;
            ErrorBar.Message = string.Empty;
            ErrorBar.IsOpen = true;
            args.Cancel = true;
        }
        finally
        {
            _saving = false;
            BusyBar.Visibility = Visibility.Collapsed;
            IsPrimaryButtonEnabled = true;
            deferral.Complete();
        }
    }

    private static int ParsePort(string? text, int fallback)
        => int.TryParse(text?.Trim(), out var port) && port > 0 && port < 65536 ? port : fallback;

    private static string PickColor(string email)
    {
        var hash = 0;
        foreach (var c in email) hash = (hash * 31 + c) & 0x7FFFFFFF;
        return Palette[hash % Palette.Length];
    }
}






