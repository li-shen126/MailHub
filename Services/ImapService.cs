using MailHub.Models;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Security;
using MimeKit;

namespace MailHub.Services;

public sealed class SyncResult
{
    public bool Ok { get; set; }
    public int NewCount { get; set; }
    public string? Error { get; set; }
    public List<MailMessageItem> NewMessages { get; } = new();
}

/// <summary>IMAP 同步：拉取收件箱最近若干封邮件摘要，按需下载正文。</summary>
public sealed class ImapService
{
    private readonly Database _db;

    public ImapService(Database db) => _db = db;

    public static SecureSocketOptions SecurityFor(string security, int port) => security switch
    {
        "none" => SecureSocketOptions.None,
        "starttls" => SecureSocketOptions.StartTlsWhenAvailable,
        _ => SecureSocketOptions.SslOnConnect
    };

    /// <summary>
    /// 网易（163/126/yeah）和部分国内邮箱要求客户端先发送 IMAP ID 命令，
    /// 否则会以 "Unsafe Login. Please contact kefu@188.com" 拒绝登录。
    /// </summary>
    private static void SendClientId(ImapClient client)
    {
        try
        {
            if (!client.Capabilities.HasFlag(ImapCapabilities.Id)) return;
            client.Identify(new ImapImplementation
            {
                Name = "MailHub",
                Version = "0.1.0",
                Vendor = "MailHub",
                Address = "noreply@mailhub.local"
            });
        }
        catch
        {
            // 服务器不支持 ID 时忽略，不影响后续登录
        }
    }

    private static string UserOf(MailAccount account) =>
        string.IsNullOrWhiteSpace(account.UserName) ? account.Email : account.UserName;

    /// <summary>
    /// 登录。password 参数在 OAuth2 账号里装的是 refresh_token：
    /// Outlook 已经彻底关掉 IMAP 的密码登录，只能拿 OAuth2 访问令牌走 XOAUTH2。
    /// </summary>
    private static async Task AuthenticateAsync(ImapClient client, MailAccount account, string password,
        CancellationToken cancellationToken)
    {
        if (account.IsOAuth)
        {
            var token = await OAuthService.GetTokenAsync(account, password, cancellationToken);
            await client.AuthenticateAsync(new SaslMechanismOAuth2(UserOf(account), token.AccessToken), cancellationToken);
            return;
        }

        await client.AuthenticateAsync(UserOf(account), password, cancellationToken);
    }

    /// <summary>测试 IMAP 连接与登录，成功返回收件箱邮件数。</summary>
    public async Task<int> TestConnectionAsync(MailAccount account, string password,
        CancellationToken cancellationToken = default)
    {
        using var client = new ImapClient();
        try
        {
            await client.ConnectAsync(account.ImapHost, account.ImapPort,
                SecurityFor(account.ImapSecurity, account.ImapPort), cancellationToken);
            SendClientId(client);
            await AuthenticateAsync(client, account, password, cancellationToken);
            var inbox = client.Inbox;
            await inbox.OpenAsync(FolderAccess.ReadOnly, cancellationToken);
            return inbox.Count;
        }
        finally
        {
            if (client.IsConnected)
            {
                try { await client.DisconnectAsync(true, CancellationToken.None); } catch { /* ignore */ }
            }
        }
    }

    public async Task<SyncResult> SyncAccountAsync(MailAccount account, string password, int limit, bool cacheBodies,
        CancellationToken cancellationToken = default)
    {
        var result = new SyncResult();
        if (string.IsNullOrWhiteSpace(account.ImapHost))
        {
            result.Error = "未配置 IMAP 服务器地址";
            return result;
        }

        using var client = new ImapClient();
        try
        {
            await client.ConnectAsync(account.ImapHost, account.ImapPort,
                SecurityFor(account.ImapSecurity, account.ImapPort), cancellationToken);
            SendClientId(client);
            await AuthenticateAsync(client, account, password, cancellationToken);
            var inbox = client.Inbox;
            await inbox.OpenAsync(FolderAccess.ReadOnly, cancellationToken);
            if (inbox.Count == 0)
            {
                result.Ok = true;
                return result;
            }

            var take = Math.Clamp(limit, 1, 500);
            var start = Math.Max(0, inbox.Count - take);
            var summaries = await inbox.FetchAsync(start, inbox.Count - 1,
                MessageSummaryItems.UniqueId | MessageSummaryItems.Flags | MessageSummaryItems.Size |
                MessageSummaryItems.Envelope | MessageSummaryItems.InternalDate | MessageSummaryItems.BodyStructure,
                cancellationToken);

            var items = new List<MailMessageItem>();
            foreach (var s in summaries)
            {
                if (!s.UniqueId.IsValid) continue;
                var env = s.Envelope;
                var from = env?.From?.Mailboxes?.FirstOrDefault();
                items.Add(new MailMessageItem
                {
                    AccountId = account.Id,
                    AccountEmail = account.Email,
                    AccountName = account.DisplayName,
                    AccountColor = account.Color,
                    Folder = "INBOX",
                    Uid = s.UniqueId.Id,
                    MessageId = env?.MessageId,
                    Subject = env?.Subject ?? "（无主题）",
                    FromName = from?.Name ?? string.Empty,
                    FromAddress = from?.Address ?? string.Empty,
                    ToAddresses = env?.To is null ? account.Email : string.Join("; ", env.To.Mailboxes.Select(m => m.Address)),
                    CcAddresses = env?.Cc is null ? string.Empty : string.Join("; ", env.Cc.Mailboxes.Select(m => m.Address)),
                    Date = s.Date,
                    Snippet = string.Empty,
                    IsRead = s.Flags?.HasFlag(MessageFlags.Seen) == true,
                    IsStarred = s.Flags?.HasFlag(MessageFlags.Flagged) == true,
                    HasAttachments = HasAttachment(s.Body),
                    Size = (long)(s.Size ?? 0)
                });
            }

            items.Sort((a, b) => b.Date.CompareTo(a.Date));
            result.NewCount = await _db.UpsertMessagesAsync(account.Id, "INBOX", items);
            foreach (var i in items) if (i.Id > 0) result.NewMessages.Add(i);

            if (cacheBodies && result.NewMessages.Count > 0)
            {
                foreach (var item in result.NewMessages.Take(15))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (item.Size > 3 * 1024 * 1024) continue;
                    try
                    {
                        await CacheBodyAsync(inbox, item, cancellationToken);
                    }
                    catch (Exception ex)
                    {
                        AppLog.Error($"下载正文失败 uid={item.Uid}", ex);
                    }
                }
            }

            result.Ok = true;
        }
        catch (OperationCanceledException)
        {
            result.Error = "已取消";
        }
        catch (AuthenticationException ex)
        {
            result.Error = DescribeAuthFailure(ex.Message);
        }
        catch (SslHandshakeException ex)
        {
            result.Error = "TLS 握手失败，请检查加密方式与端口：" + ex.Message;
        }
        catch (Exception ex)
        {
            result.Error = ex.Message.Contains("LOGIN", StringComparison.OrdinalIgnoreCase)
                ? DescribeAuthFailure(ex.Message)
                : ex.Message;
            AppLog.Error("IMAP 同步异常", ex);
        }
        finally
        {
            if (client.IsConnected)
            {
                try { await client.DisconnectAsync(true, CancellationToken.None); } catch { /* ignore */ }
            }
        }

        return result;
    }

    /// <summary>按需下载一封邮件的正文并写入本地缓存。</summary>
    public async Task<(string? Text, string? Html)> DownloadBodyAsync(MailAccount account, string password, uint uid,
        CancellationToken cancellationToken = default)
    {
        using var client = new ImapClient();
        try
        {
            await client.ConnectAsync(account.ImapHost, account.ImapPort,
                SecurityFor(account.ImapSecurity, account.ImapPort), cancellationToken);
            SendClientId(client);
            await AuthenticateAsync(client, account, password, cancellationToken);
            var inbox = client.Inbox;
            await inbox.OpenAsync(FolderAccess.ReadOnly, cancellationToken);
            var message = await inbox.GetMessageAsync(new UniqueId(uid), cancellationToken);
            return (message.TextBody, message.HtmlBody);
        }
        finally
        {
            if (client.IsConnected)
            {
                try { await client.DisconnectAsync(true, CancellationToken.None); } catch { /* ignore */ }
            }
        }
    }

    private async Task CacheBodyAsync(IMailFolder inbox, MailMessageItem item, CancellationToken ct)
    {
        var message = await inbox.GetMessageAsync(new UniqueId(item.Uid), ct);
        var text = message.TextBody;
        var html = message.HtmlBody;
        var snippet = HtmlText.Snippet(text ?? HtmlText.Strip(html));
        item.BodyText = text;
        item.BodyHtml = html;
        item.Snippet = snippet;
        await _db.SetBodyAsync(item.Id, text, html, snippet);
    }

    /// <summary>把各家服务商的原始报错翻译成能照着做的中文提示。</summary>
    public static string DescribeAuthFailure(string raw)
    {
        if (raw.Contains("LOGIN command is disabled", StringComparison.OrdinalIgnoreCase))
            return "该服务器已停用密码登录（LOGIN disabled），需要应用专用密码或 OAuth2；账号仍可先保存，等拿到应用密码再同步。";
        if (raw.Contains("Unsafe Login", StringComparison.OrdinalIgnoreCase))
            return "服务商认为这次登录不安全（Unsafe Login）：请在网页端开启 IMAP 并改用客户端授权码，而不是网页登录密码。";
        if (raw.Contains("Application-specific password", StringComparison.OrdinalIgnoreCase) ||
            raw.Contains("Web login required", StringComparison.OrdinalIgnoreCase))
            return "需要用应用专用密码登录（服务商已禁止直接用账号密码）。";
        if (raw.Contains("unexpectedly disconnected", StringComparison.OrdinalIgnoreCase) ||
            raw.Contains("ServiceNotAvailable", StringComparison.OrdinalIgnoreCase))
            return "服务器拒绝后直接断开了连接：多半是授权码不对，或该邮箱还没在网页端开启 IMAP 服务。";
        if (raw.Contains("AUTHENTICATIONFAILED", StringComparison.OrdinalIgnoreCase) ||
            raw.Contains("Invalid credentials", StringComparison.OrdinalIgnoreCase) ||
            raw.Contains("authenticate", StringComparison.OrdinalIgnoreCase))
            return "认证失败：请确认用的是授权码而不是网页登录密码，并已在网页端开启 IMAP 服务。";
        return "登录失败：" + raw;
    }

    private static bool HasAttachment(BodyPart? part)
    {
        switch (part)
        {
            case BodyPartMultipart multipart:
                return multipart.BodyParts.Any(HasAttachment);
            case BodyPartBasic basic:
                return !string.IsNullOrEmpty(basic.FileName) || basic.ContentDisposition?.IsAttachment == true;
            default:
                return false;
        }
    }
}

