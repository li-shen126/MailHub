using MailHub.Models;
using Microsoft.UI.Dispatching;

namespace MailHub.Services;

/// <summary>进程级服务容器。页面通过它拿到数据库与邮件服务。</summary>
public static class AppServices
{
    public static Database Db { get; private set; } = null!;
    public static ImapService Imap { get; private set; } = null!;
    public static SmtpService Smtp { get; private set; } = null!;
    public static SyncCoordinator Sync { get; } = new();
    public static AppSettings Settings { get; private set; } = new();
    public static string DataDirectory { get; private set; } = string.Empty;
    public static string CacheDirectory => Path.Combine(DataDirectory, "cache");
    public static DispatcherQueue? UiQueue { get; set; }

    /// <summary>账号列表发生变化（增删改、未读数刷新）。</summary>
    public static event EventHandler? AccountsChanged;

    /// <summary>本地邮件缓存发生变化（同步完成、已读状态改变）。</summary>
    public static event EventHandler? MessagesChanged;

    public static void RaiseAccountsChanged() => AccountsChanged?.Invoke(null, EventArgs.Empty);
    public static void RaiseMessagesChanged() => MessagesChanged?.Invoke(null, EventArgs.Empty);

    /// <summary>把动作切回 UI 线程。</summary>
    public static void Post(Action action)
    {
        if (UiQueue is null || UiQueue.HasThreadAccess) action();
        else UiQueue.TryEnqueue(() => action());
    }

    public static async Task InitializeAsync()
    {
        DataDirectory = ResolveDataDirectory();
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(CacheDirectory);
        AppLog.Init(Path.Combine(DataDirectory, "logs"));
        MigrateLegacyDataDirectory(DataDirectory);

        Db = await Database.OpenAsync(Path.Combine(DataDirectory, "mailhub.db"));
        Imap = new ImapService(Db);
        Smtp = new SmtpService();
        Settings = await Db.LoadSettingsAsync();
        AppLog.Info("应用初始化完成，数据目录 " + DataDirectory);
    }

    /// <summary>初始化失败时的可读原因（正常为 null）。</summary>
    public static string? StartupError { get; set; }

    /// <summary>
    /// 数据目录解析顺序：环境变量 MAILHUB_DATA_DIR → %LOCALAPPDATA%\MailHub →
    /// 用户目录\MailHub → 程序目录下的 MailHubData（便携模式）。
    /// %LOCALAPPDATA% 不随程序目录变化，所以删除/更换发布包目录不会丢账号。
    /// </summary>
    private static string ResolveDataDirectory()
    {
        // 先找「已经有数据库」的目录：换成新版本的包、或者程序目录变了，
        // 只要任意一个候选目录里已经有账号数据，就继续用它，绝不另建空库。
        foreach (var candidate in DataDirectoryCandidates())
        {
            if (string.IsNullOrWhiteSpace(candidate)) continue;
            if (!File.Exists(Path.Combine(candidate, "mailhub.db"))) continue;
            if (CanWrite(candidate)) return candidate;
        }

        // 都没有数据时，按可写性挑一个（正常环境下是 %LOCALAPPDATA%\MailHub）
        foreach (var candidate in DataDirectoryCandidates())
        {
            if (string.IsNullOrWhiteSpace(candidate)) continue;
            if (CanWrite(candidate)) return candidate;
        }

        return Path.Combine(AppContext.BaseDirectory, "MailHubData");
    }

    private static bool CanWrite(string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);
            var probe = Path.Combine(directory, ".write-test");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static IEnumerable<string> DataDirectoryCandidates()
    {
        var fromEnv = Environment.GetEnvironmentVariable("MAILHUB_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(fromEnv)) yield return fromEnv!;

        yield return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MailHub");
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "MailHub");
        yield return Path.Combine(AppContext.BaseDirectory, "MailHubData");
    }

    /// <summary>
    /// 旧版本可能把数据库写在程序目录（便携目录）或用户目录下。
    /// 新目录里还没有数据库时，把旧库连同 WAL 一起搬过来，避免「换了个包账号就没了」。
    /// </summary>
    private static void MigrateLegacyDataDirectory(string target)
    {
        var targetDb = Path.Combine(target, "mailhub.db");
        if (File.Exists(targetDb)) return;

        foreach (var legacy in DataDirectoryCandidates())
        {
            if (string.IsNullOrWhiteSpace(legacy)) continue;
            if (string.Equals(Path.GetFullPath(legacy), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
                continue;

            var legacyDb = Path.Combine(legacy, "mailhub.db");
            if (!File.Exists(legacyDb)) continue;

            try
            {
                File.Copy(legacyDb, targetDb, overwrite: false);
                foreach (var suffix in new[] { "-wal", "-shm" })
                {
                    var src = legacyDb + suffix;
                    if (File.Exists(src)) File.Copy(src, targetDb + suffix, overwrite: true);
                }
                AppLog.Info($"已把旧数据目录的账号数据迁移到 {target}（来源 {legacy}）");
                return;
            }
            catch (Exception ex)
            {
                AppLog.Error($"迁移旧数据目录失败（来源 {legacy}）", ex);
            }
        }
    }

    /// <summary>取出账号密码明文（已用 DPAPI 解密）。OAuth2 账号里这是 refresh_token。</summary>
    public static async Task<string> GetPasswordAsync(MailAccount account)
    {
        var missing = account.IsOAuth
            ? "这个账号还没有完成 Microsoft 授权，请编辑账号点一次「用 Microsoft 账号登录」。"
            : "该账号没有保存密码，请编辑账号后重新输入授权码。";

        var cipher = await Db.GetSecretAsync(account.Id);
        if (string.IsNullOrWhiteSpace(cipher)) throw new InvalidOperationException(missing);

        var plain = SecretProtector.Unprotect(cipher);
        if (plain is null)
        {
            // 兼容早期版本：那时密码是明文直接写库的，这里读出来顺手用密文覆盖一次
            AppLog.Info($"账号 {account.Email} 保存的是旧格式密码，已自动升级为 DPAPI 密文");
            plain = cipher;
            await Db.UpdateAccountAsync(account, cipher);
        }

        if (string.IsNullOrEmpty(plain)) throw new InvalidOperationException(missing);
        return plain;
    }

    public static async Task RefreshUnreadCountsAsync(IReadOnlyList<MailAccount> accounts)
    {
        var counts = await Db.GetUnreadCountsAsync();
        foreach (var account in accounts)
            account.UnreadCount = counts.TryGetValue(account.Id, out var n) ? n : 0;
    }

    public static string ThemeLabel(string theme) => theme switch
    {
        "light" => "浅色",
        "dark" => "深色",
        _ => "跟随系统"
    };
}
