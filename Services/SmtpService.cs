using MailHub.Models;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace MailHub.Services;

public sealed class MailDraft
{
    public string To { get; set; } = string.Empty;
    public string Cc { get; set; } = string.Empty;
    public string Subject { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public bool IsHtml { get; set; }
}

/// <summary>SMTP 发信。支持纯文本 / HTML，多个收件人用分号或逗号分隔。</summary>
public sealed class SmtpService
{
    public async Task SendAsync(MailAccount account, string password, MailDraft draft,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(account.SmtpHost))
            throw new InvalidOperationException("该账号未配置 SMTP 服务器，无法发信。");
        var recipients = SplitAddresses(draft.To);
        if (recipients.Count == 0) throw new InvalidOperationException("请至少填写一个收件人。");

        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(account.DisplayName, account.Email));
        foreach (var to in recipients) message.To.Add(MailboxAddress.Parse(to));
        foreach (var cc in SplitAddresses(draft.Cc)) message.Cc.Add(MailboxAddress.Parse(cc));
        message.Subject = draft.Subject ?? string.Empty;

        var builder = new BodyBuilder();
        if (draft.IsHtml) builder.HtmlBody = draft.Body;
        else builder.TextBody = draft.Body;
        message.Body = builder.ToMessageBody();

        using var client = new SmtpClient();
        try
        {
            await client.ConnectAsync(account.SmtpHost, account.SmtpPort,
                ImapService.SecurityFor(account.SmtpSecurity, account.SmtpPort), cancellationToken);

            var user = string.IsNullOrWhiteSpace(account.UserName) ? account.Email : account.UserName;
            if (account.IsOAuth)
            {
                // OAuth2 账号：password 装的是 refresh_token，先换访问令牌再走 XOAUTH2
                var token = await OAuthService.GetTokenAsync(account, password, cancellationToken);
                await client.AuthenticateAsync(new SaslMechanismOAuth2(user, token.AccessToken), cancellationToken);
            }
            else
            {
                await client.AuthenticateAsync(user, password, cancellationToken);
            }

            await client.SendAsync(message, cancellationToken);
            await client.DisconnectAsync(true, cancellationToken);
        }
        catch (AuthenticationException)
        {
            throw new InvalidOperationException("发信登录失败：账号或密码/授权码不正确。");
        }
        catch (SslHandshakeException ex)
        {
            throw new InvalidOperationException("发信 TLS 握手失败，请检查加密方式与端口：" + ex.Message);
        }
    }

    private static List<string> SplitAddresses(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? new List<string>()
            : value.Split(new[] { ';', ',', '\n', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                   .Where(v => v.Contains('@'))
                   .ToList();
}
