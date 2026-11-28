namespace MailHub.Models;

/// <summary>常见邮箱服务商的服务器预设。添加账号时一键填充。</summary>
public sealed record ProviderPreset(
    string Key,
    string Name,
    string ImapHost,
    int ImapPort,
    string ImapSecurity,
    string SmtpHost,
    int SmtpPort,
    string SmtpSecurity,
    string Hint)
{
    public static readonly IReadOnlyList<ProviderPreset> All = new List<ProviderPreset>
    {
        new("qq", "QQ 邮箱（推荐先试）", "imap.qq.com", 993, "ssl",
            "smtp.qq.com", 465, "ssl", "密码处填写 QQ 邮箱「授权码」（QQ 邮箱 → 设置 → 账户 → 开启 IMAP/SMTP 后获取）。"),
        new("163", "网易 163", "imap.163.com", 993, "ssl",
            "smtp.163.com", 465, "ssl", "密码处填写客户端授权码，并在网页端开启 IMAP/SMTP 服务。"),
        new("126", "网易 126", "imap.126.com", 993, "ssl",
            "smtp.126.com", 465, "ssl", "密码处填写客户端授权码，并在网页端开启 IMAP/SMTP 服务。"),
        new("gmail", "Gmail", "imap.gmail.com", 993, "ssl",
            "smtp.gmail.com", 587, "starttls", "需开启两步验证并生成「应用专用密码」；Google 已限制直接密码登录。"),
        new("outlook", "Outlook / Microsoft 365", "outlook.office365.com", 993, "ssl",
            "smtp.office365.com", 587, "starttls", "微软已停用 IMAP 密码登录，请用下方的「用 Microsoft 账号登录」完成授权（不要再填密码）。"),
        new("yahoo", "Yahoo", "imap.mail.yahoo.com", 993, "ssl",
            "smtp.mail.yahoo.com", 465, "ssl", "需在账号安全里生成「应用密码」。"),
        new("icloud", "iCloud", "imap.mail.me.com", 993, "ssl",
            "smtp.mail.me.com", 587, "starttls", "需在 Apple ID 生成 App 专用密码。"),
        new("custom", "自定义 IMAP / SMTP", "", 993, "ssl",
            "", 465, "ssl", "手动填写服务器地址与端口；企业邮箱/自建服务器都选这个。")
    };

    public static ProviderPreset Find(string? key)
        => All.FirstOrDefault(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase)) ?? All[^1];
}
