using System.Text.Json;
using System.Text.Json.Serialization;
using MailHub.Models;

namespace MailHub.Services;

/// <summary>
/// 账号备份 / 恢复。数据本来就存在固定目录（%LOCALAPPDATA%\MailHub），
/// 换发布包不会丢；这个服务是给「换电脑 / 重装系统 / 想手动留一份」用的。
/// 备份文件里保存的是 DPAPI 密文，只有同一台机器的同一个 Windows 用户能解密，
/// 所以恢复到别的机器后需要重新填一次授权码。
/// </summary>
public static class BackupService
{
    public sealed class BackupFile
    {
        [JsonPropertyName("app")] public string App { get; set; } = "MailHub";
        [JsonPropertyName("version")] public int Version { get; set; } = 1;
        [JsonPropertyName("exportedAt")] public DateTimeOffset ExportedAt { get; set; } = DateTimeOffset.Now;
        [JsonPropertyName("accounts")] public List<BackupAccount> Accounts { get; set; } = new();
        [JsonPropertyName("settings")] public AppSettings? Settings { get; set; }
    }

    public sealed class BackupAccount
    {
        [JsonPropertyName("email")] public string Email { get; set; } = string.Empty;
        [JsonPropertyName("displayName")] public string DisplayName { get; set; } = string.Empty;
        [JsonPropertyName("provider")] public string Provider { get; set; } = "custom";
        [JsonPropertyName("imapHost")] public string ImapHost { get; set; } = string.Empty;
        [JsonPropertyName("imapPort")] public int ImapPort { get; set; } = 993;
        [JsonPropertyName("imapSecurity")] public string ImapSecurity { get; set; } = "ssl";
        [JsonPropertyName("smtpHost")] public string SmtpHost { get; set; } = string.Empty;
        [JsonPropertyName("smtpPort")] public int SmtpPort { get; set; } = 465;
        [JsonPropertyName("smtpSecurity")] public string SmtpSecurity { get; set; } = "ssl";
        [JsonPropertyName("userName")] public string UserName { get; set; } = string.Empty;
        [JsonPropertyName("color")] public string Color { get; set; } = "#4C6FFF";
        [JsonPropertyName("secret")] public string? Secret { get; set; }
        [JsonPropertyName("enabled")] public bool Enabled { get; set; } = true;
    }

    public static async Task<int> ExportAsync(string path)
    {
        var (count, json) = await BuildExportAsync();
        await File.WriteAllTextAsync(path, json);
        AppLog.Info($"已导出 {count} 个账号到 {path}");
        return count;
    }

    /// <summary>生成备份内容（由页面用 StorageFile 写出，避免路径权限问题）。</summary>
    public static async Task<(int Count, string Json)> BuildExportAsync()
    {
        var accounts = await AppServices.Db.GetAccountsAsync();
        var file = new BackupFile { Settings = AppServices.Settings };

        foreach (var account in accounts)
        {
            file.Accounts.Add(new BackupAccount
            {
                Email = account.Email,
                DisplayName = account.DisplayName,
                Provider = account.Provider,
                ImapHost = account.ImapHost,
                ImapPort = account.ImapPort,
                ImapSecurity = account.ImapSecurity,
                SmtpHost = account.SmtpHost,
                SmtpPort = account.SmtpPort,
                SmtpSecurity = account.SmtpSecurity,
                UserName = account.UserName,
                Color = account.Color,
                Secret = await AppServices.Db.GetSecretAsync(account.Id),
                Enabled = account.Enabled
            });
        }

        var json = JsonSerializer.Serialize(file, new JsonSerializerOptions { WriteIndented = true });
        AppLog.Info($"已生成备份内容，共 {file.Accounts.Count} 个账号");
        return (file.Accounts.Count, json);
    }

    /// <summary>返回 (新增, 跳过)。</summary>
    public static async Task<(int Added, int Skipped)> ImportAsync(string path)
    {
        var json = await File.ReadAllTextAsync(path);
        return await ImportJsonAsync(json);
    }

    public static async Task<(int Added, int Skipped)> ImportJsonAsync(string json)
    {
        var file = JsonSerializer.Deserialize<BackupFile>(json)
                   ?? throw new InvalidOperationException("备份文件格式无法识别。");

        var existing = await AppServices.Db.GetAccountsAsync();
        var emails = existing.Select(a => a.Email).ToHashSet(StringComparer.OrdinalIgnoreCase);

        int added = 0, skipped = 0;
        foreach (var item in file.Accounts)
        {
            if (string.IsNullOrWhiteSpace(item.Email) || emails.Contains(item.Email))
            {
                skipped++;
                continue;
            }

            var account = new MailAccount
            {
                Email = item.Email,
                DisplayName = item.DisplayName,
                Provider = item.Provider,
                ImapHost = item.ImapHost,
                ImapPort = item.ImapPort,
                ImapSecurity = item.ImapSecurity,
                SmtpHost = item.SmtpHost,
                SmtpPort = item.SmtpPort,
                SmtpSecurity = item.SmtpSecurity,
                UserName = string.IsNullOrWhiteSpace(item.UserName) ? item.Email : item.UserName,
                Color = item.Color,
                Enabled = item.Enabled
            };

            await AppServices.Db.InsertAccountAsync(account, item.Secret);
            emails.Add(item.Email);
            added++;
        }

        AppLog.Info($"从备份恢复账号：新增 {added} 个，跳过 {skipped} 个");
        return (added, skipped);
    }
}
