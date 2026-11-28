using System.Globalization;
using MailHub.Models;
using Microsoft.Data.Sqlite;

namespace MailHub.Services;

/// <summary>SQLite 本地缓存：账号、邮件摘要/正文、设置。所有访问串行化，避免多线程同步冲突。</summary>
public sealed class Database : IAsyncDisposable
{
    private const string Schema = """
        CREATE TABLE IF NOT EXISTS accounts (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            email TEXT NOT NULL UNIQUE,
            display_name TEXT NOT NULL DEFAULT '',
            provider TEXT NOT NULL DEFAULT 'custom',
            imap_host TEXT NOT NULL DEFAULT '',
            imap_port INTEGER NOT NULL DEFAULT 993,
            imap_security TEXT NOT NULL DEFAULT 'ssl',
            smtp_host TEXT NOT NULL DEFAULT '',
            smtp_port INTEGER NOT NULL DEFAULT 465,
            smtp_security TEXT NOT NULL DEFAULT 'ssl',
            username TEXT NOT NULL DEFAULT '',
            color TEXT NOT NULL DEFAULT '#0078D4',
            secret TEXT,
            auth_kind TEXT NOT NULL DEFAULT 'password',
            oauth_client_id TEXT NOT NULL DEFAULT '',
            oauth_tenant TEXT NOT NULL DEFAULT 'common',
            enabled INTEGER NOT NULL DEFAULT 1,
            last_sync_at TEXT,
            last_error TEXT,
            created_at TEXT NOT NULL
        );

        CREATE TABLE IF NOT EXISTS messages (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            account_id INTEGER NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
            folder TEXT NOT NULL DEFAULT 'INBOX',
            uid INTEGER NOT NULL,
            message_id TEXT,
            subject TEXT NOT NULL DEFAULT '',
            from_name TEXT NOT NULL DEFAULT '',
            from_address TEXT NOT NULL DEFAULT '',
            to_addresses TEXT NOT NULL DEFAULT '',
            cc_addresses TEXT NOT NULL DEFAULT '',
            date_utc TEXT NOT NULL,
            snippet TEXT NOT NULL DEFAULT '',
            body_text TEXT,
            body_html TEXT,
            is_read INTEGER NOT NULL DEFAULT 0,
            is_starred INTEGER NOT NULL DEFAULT 0,
            is_junk INTEGER NOT NULL DEFAULT 0,
            has_attachments INTEGER NOT NULL DEFAULT 0,
            size INTEGER NOT NULL DEFAULT 0,
            UNIQUE(account_id, folder, uid)
        );

        CREATE INDEX IF NOT EXISTS idx_messages_date ON messages(date_utc DESC);
        CREATE INDEX IF NOT EXISTS idx_messages_account ON messages(account_id, is_read);

        CREATE TABLE IF NOT EXISTS settings (
            key TEXT PRIMARY KEY,
            value TEXT NOT NULL
        );
        """;

    private readonly SqliteConnection _conn;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private Database(SqliteConnection conn) => _conn = conn;

    public static async Task<Database> OpenAsync(string path)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path }.ToString());
        await conn.OpenAsync();
        var db = new Database(conn);
        await db.EnsureSchemaAsync();
        return db;
    }

    private async Task EnsureSchemaAsync()
    {
        await _gate.WaitAsync();
        try
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = Schema;
            await cmd.ExecuteNonQueryAsync();

            // 老版本数据库没有 is_junk 列，这里幂等补上（SQLite 的 ADD COLUMN 不支持 IF NOT EXISTS）
            try
            {
                using var alter = _conn.CreateCommand();
                alter.CommandText = "ALTER TABLE messages ADD COLUMN is_junk INTEGER NOT NULL DEFAULT 0;";
                await alter.ExecuteNonQueryAsync();
            }
            catch (SqliteException)
            {
                // 列已存在
            }

            // OAuth2 支持（Outlook 已停用 IMAP 密码登录），老库同样幂等补列
            foreach (var ddl in new[]
                     {
                         "ALTER TABLE accounts ADD COLUMN auth_kind TEXT NOT NULL DEFAULT 'password';",
                         "ALTER TABLE accounts ADD COLUMN oauth_client_id TEXT NOT NULL DEFAULT '';",
                         "ALTER TABLE accounts ADD COLUMN oauth_tenant TEXT NOT NULL DEFAULT 'common';"
                     })
            {
                try
                {
                    using var alter = _conn.CreateCommand();
                    alter.CommandText = ddl;
                    await alter.ExecuteNonQueryAsync();
                }
                catch (SqliteException)
                {
                    // 列已存在
                }
            }

            using var pragma = _conn.CreateCommand();
            pragma.CommandText = "PRAGMA foreign_keys = ON; PRAGMA journal_mode = WAL;";
            await pragma.ExecuteNonQueryAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    // ---------------------------------------------------------------- accounts

    public async Task<List<MailAccount>> GetAccountsAsync()
    {
        await _gate.WaitAsync();
        try
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                SELECT id, email, display_name, provider, imap_host, imap_port, imap_security,
                       smtp_host, smtp_port, smtp_security, username, color, enabled, last_sync_at, last_error,
                       auth_kind, oauth_client_id, oauth_tenant
                FROM accounts ORDER BY id;
                """;
            using var reader = await cmd.ExecuteReaderAsync();
            var list = new List<MailAccount>();
            while (await reader.ReadAsync())
            {
                list.Add(new MailAccount
                {
                    Id = reader.GetInt32(0),
                    Email = reader.GetString(1),
                    DisplayName = reader.GetString(2),
                    Provider = reader.GetString(3),
                    ImapHost = reader.GetString(4),
                    ImapPort = reader.GetInt32(5),
                    ImapSecurity = reader.GetString(6),
                    SmtpHost = reader.GetString(7),
                    SmtpPort = reader.GetInt32(8),
                    SmtpSecurity = reader.GetString(9),
                    UserName = reader.GetString(10),
                    Color = reader.GetString(11),
                    Enabled = reader.GetInt32(12) != 0,
                    LastSyncAt = ParseDate(reader.IsDBNull(13) ? null : reader.GetString(13)),
                    LastError = reader.IsDBNull(14) ? null : reader.GetString(14),
                    AuthKind = reader.IsDBNull(15) ? "password" : reader.GetString(15),
                    OAuthClientId = reader.IsDBNull(16) ? string.Empty : reader.GetString(16),
                    OAuthTenant = reader.IsDBNull(17) ? "common" : reader.GetString(17)
                });
            }
            return list;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<int> InsertAccountAsync(MailAccount account, string? secret)
    {
        await _gate.WaitAsync();
        try
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO accounts(email, display_name, provider, imap_host, imap_port, imap_security,
                                     smtp_host, smtp_port, smtp_security, username, color, secret,
                                     auth_kind, oauth_client_id, oauth_tenant, enabled, created_at)
                VALUES(@email, @display, @provider, @imapHost, @imapPort, @imapSec,
                       @smtpHost, @smtpPort, @smtpSec, @user, @color, @secret,
                       @authKind, @oauthClient, @enabled, @created);
                SELECT last_insert_rowid();
                """;
            BindAccount(cmd, account);
            // 密码在入库前统一用 DPAPI 加密，磁盘上永不出现明文
            cmd.Parameters.AddWithValue("@secret",
                string.IsNullOrEmpty(secret) ? DBNull.Value : SecretProtector.Protect(secret));
            cmd.Parameters.AddWithValue("@created", DateTimeOffset.UtcNow.ToString("o", CultureInfo.InvariantCulture));
            var id = Convert.ToInt32(await cmd.ExecuteScalarAsync());
            account.Id = id;
            return id;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task UpdateAccountAsync(MailAccount account, string? secret)
    {
        await _gate.WaitAsync();
        try
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                UPDATE accounts SET email=@email, display_name=@display, provider=@provider,
                       imap_host=@imapHost, imap_port=@imapPort, imap_security=@imapSec,
                       smtp_host=@smtpHost, smtp_port=@smtpPort, smtp_security=@smtpSec,
                       username=@user, color=@color, auth_kind=@authKind, oauth_client_id=@oauthClient, oauth_tenant=@oauthTenant,
                       enabled=@enabled
                WHERE id=@id;
                """;
            BindAccount(cmd, account);
            cmd.Parameters.AddWithValue("@id", account.Id);
            await cmd.ExecuteNonQueryAsync();

            if (!string.IsNullOrEmpty(secret))
            {
                using var sec = _conn.CreateCommand();
                sec.CommandText = "UPDATE accounts SET secret=@secret WHERE id=@id;";
                sec.Parameters.AddWithValue("@secret", SecretProtector.Protect(secret));
                sec.Parameters.AddWithValue("@id", account.Id);
                await sec.ExecuteNonQueryAsync();
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private static void BindAccount(SqliteCommand cmd, MailAccount a)
    {
        cmd.Parameters.AddWithValue("@email", a.Email);
        cmd.Parameters.AddWithValue("@display", a.DisplayName);
        cmd.Parameters.AddWithValue("@provider", a.Provider);
        cmd.Parameters.AddWithValue("@imapHost", a.ImapHost);
        cmd.Parameters.AddWithValue("@imapPort", a.ImapPort);
        cmd.Parameters.AddWithValue("@imapSec", a.ImapSecurity);
        cmd.Parameters.AddWithValue("@smtpHost", a.SmtpHost);
        cmd.Parameters.AddWithValue("@smtpPort", a.SmtpPort);
        cmd.Parameters.AddWithValue("@smtpSec", a.SmtpSecurity);
        cmd.Parameters.AddWithValue("@user", a.UserName);
        cmd.Parameters.AddWithValue("@color", a.Color);
        cmd.Parameters.AddWithValue("@authKind", string.IsNullOrWhiteSpace(a.AuthKind) ? "password" : a.AuthKind);
        cmd.Parameters.AddWithValue("@oauthClient", a.OAuthClientId ?? string.Empty);
        cmd.Parameters.AddWithValue("@oauthTenant", string.IsNullOrWhiteSpace(a.OAuthTenant) ? "common" : a.OAuthTenant);
        cmd.Parameters.AddWithValue("@enabled", a.Enabled ? 1 : 0);
    }

    /// <summary>返回 DPAPI 密文（未解密）。</summary>
    public async Task<string?> GetSecretAsync(int accountId)
    {
        await _gate.WaitAsync();
        try
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT secret FROM accounts WHERE id=@id;";
            cmd.Parameters.AddWithValue("@id", accountId);
            var result = await cmd.ExecuteScalarAsync();
            return result is string s && s.Length > 0 ? s : null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DeleteAccountAsync(int accountId)
    {
        await _gate.WaitAsync();
        try
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "DELETE FROM accounts WHERE id=@id; DELETE FROM messages WHERE account_id=@id;";
            cmd.Parameters.AddWithValue("@id", accountId);
            await cmd.ExecuteNonQueryAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SetSyncStatusAsync(int accountId, DateTimeOffset? lastSync, string? error)
    {
        await _gate.WaitAsync();
        try
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "UPDATE accounts SET last_sync_at=@sync, last_error=@err WHERE id=@id;";
            cmd.Parameters.AddWithValue("@sync", lastSync is null ? DBNull.Value : lastSync.Value.ToString("o", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("@err", (object?)error ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@id", accountId);
            await cmd.ExecuteNonQueryAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    // ---------------------------------------------------------------- messages

    /// <summary>批量写入/更新邮件摘要，返回新增条数。已存在的邮件保留本地已读与星标状态。</summary>
    public async Task<int> UpsertMessagesAsync(int accountId, string folder, IReadOnlyList<MailMessageItem> items)
    {
        if (items.Count == 0) return 0;
        await _gate.WaitAsync();
        try
        {
            var existing = new HashSet<uint>();
            using (var q = _conn.CreateCommand())
            {
                q.CommandText = "SELECT uid FROM messages WHERE account_id=@id AND folder=@folder;";
                q.Parameters.AddWithValue("@id", accountId);
                q.Parameters.AddWithValue("@folder", folder);
                using var r = await q.ExecuteReaderAsync();
                while (await r.ReadAsync()) existing.Add((uint)r.GetInt64(0));
            }

            using var tx = _conn.BeginTransaction();
            int added = 0;

            using var upsert = _conn.CreateCommand();
            upsert.Transaction = tx;
            upsert.CommandText = """
                INSERT INTO messages(account_id, folder, uid, message_id, subject, from_name, from_address,
                                     to_addresses, cc_addresses, date_utc, snippet, is_read, is_starred,
                                     has_attachments, size)
                VALUES(@acc, @folder, @uid, @msgid, @subject, @fromName, @fromAddr,
                       @to, @cc, @date, @snippet, @read, @star, @attach, @size)
                ON CONFLICT(account_id, folder, uid) DO UPDATE SET
                    subject=excluded.subject,
                    from_name=excluded.from_name,
                    from_address=excluded.from_address,
                    to_addresses=excluded.to_addresses,
                    cc_addresses=excluded.cc_addresses,
                    date_utc=excluded.date_utc,
                    has_attachments=excluded.has_attachments,
                    size=excluded.size,
                    is_read = CASE WHEN messages.is_read = 1 THEN 1 ELSE excluded.is_read END
                RETURNING id;
                """;

            foreach (var m in items)
            {
                upsert.Parameters.Clear();
                upsert.Parameters.AddWithValue("@acc", accountId);
                upsert.Parameters.AddWithValue("@folder", folder);
                upsert.Parameters.AddWithValue("@uid", (long)m.Uid);
                upsert.Parameters.AddWithValue("@msgid", (object?)m.MessageId ?? DBNull.Value);
                upsert.Parameters.AddWithValue("@subject", m.Subject ?? string.Empty);
                upsert.Parameters.AddWithValue("@fromName", m.FromName ?? string.Empty);
                upsert.Parameters.AddWithValue("@fromAddr", m.FromAddress ?? string.Empty);
                upsert.Parameters.AddWithValue("@to", m.ToAddresses ?? string.Empty);
                upsert.Parameters.AddWithValue("@cc", m.CcAddresses ?? string.Empty);
                upsert.Parameters.AddWithValue("@date", m.Date.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture));
                upsert.Parameters.AddWithValue("@snippet", m.Snippet ?? string.Empty);
                upsert.Parameters.AddWithValue("@read", m.IsRead ? 1 : 0);
                upsert.Parameters.AddWithValue("@star", m.IsStarred ? 1 : 0);
                upsert.Parameters.AddWithValue("@attach", m.HasAttachments ? 1 : 0);
                upsert.Parameters.AddWithValue("@size", m.Size);
                var idObj = await upsert.ExecuteScalarAsync();
                if (idObj is not null) m.Id = Convert.ToInt64(idObj);
                if (!existing.Contains(m.Uid)) added++;
            }

            tx.Commit();
            return added;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<List<MailMessageItem>> QueryMessagesAsync(MailFilter filter)
    {
        await _gate.WaitAsync();
        try
        {
            using var cmd = _conn.CreateCommand();
            var where = new List<string>();
            if (filter.Kind == MailListKind.Junk) where.Add("m.is_junk = 1");
            else where.Add("m.is_junk = 0");
            if (filter.Kind == MailListKind.Unread) where.Add("m.is_read = 0");
            else if (filter.Kind == MailListKind.Starred) where.Add("m.is_starred = 1");
            if (filter.Kind == MailListKind.Account) { where.Add("m.account_id = @acc"); cmd.Parameters.AddWithValue("@acc", filter.AccountId); }
            if (!string.IsNullOrWhiteSpace(filter.Search))
            {
                where.Add("(m.subject LIKE @q OR m.from_name LIKE @q OR m.from_address LIKE @q OR m.snippet LIKE @q OR m.body_text LIKE @q)");
                cmd.Parameters.AddWithValue("@q", "%" + filter.Search.Trim() + "%");
            }

            cmd.CommandText = $"""
                SELECT m.id, m.account_id, a.email, a.color, a.display_name, m.folder, m.uid, m.message_id,
                       m.subject, m.from_name, m.from_address, m.to_addresses, m.cc_addresses, m.date_utc,
                       m.snippet, m.body_text, m.body_html, m.is_read, m.is_starred, m.has_attachments, m.size,
                       m.is_junk
                FROM messages m JOIN accounts a ON a.id = m.account_id
                {(where.Count > 0 ? "WHERE " + string.Join(" AND ", where) : "")}
                ORDER BY m.date_utc DESC
                LIMIT @limit;
                """;
            cmd.Parameters.AddWithValue("@limit", filter.Limit);

            using var r = await cmd.ExecuteReaderAsync();
            var list = new List<MailMessageItem>();
            while (await r.ReadAsync()) list.Add(MapMessage(r));
            return list;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<MailMessageItem?> GetMessageAsync(long id)
    {
        await _gate.WaitAsync();
        try
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                SELECT m.id, m.account_id, a.email, a.color, a.display_name, m.folder, m.uid, m.message_id,
                       m.subject, m.from_name, m.from_address, m.to_addresses, m.cc_addresses, m.date_utc,
                       m.snippet, m.body_text, m.body_html, m.is_read, m.is_starred, m.has_attachments, m.size,
                       m.is_junk
                FROM messages m JOIN accounts a ON a.id = m.account_id
                WHERE m.id = @id;
                """;
            cmd.Parameters.AddWithValue("@id", id);
            using var r = await cmd.ExecuteReaderAsync();
            return await r.ReadAsync() ? MapMessage(r) : null;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static MailMessageItem MapMessage(SqliteDataReader r) => new()
    {
        Id = r.GetInt64(0),
        AccountId = r.GetInt32(1),
        AccountEmail = r.GetString(2),
        AccountColor = r.GetString(3),
        AccountName = r.GetString(4),
        Folder = r.GetString(5),
        Uid = (uint)r.GetInt64(6),
        MessageId = r.IsDBNull(7) ? null : r.GetString(7),
        Subject = r.GetString(8),
        FromName = r.GetString(9),
        FromAddress = r.GetString(10),
        ToAddresses = r.GetString(11),
        CcAddresses = r.GetString(12),
        Date = ParseDate(r.GetString(13)) ?? DateTimeOffset.MinValue,
        Snippet = r.GetString(14),
        BodyText = r.IsDBNull(15) ? null : r.GetString(15),
        BodyHtml = r.IsDBNull(16) ? null : r.GetString(16),
        IsRead = r.GetInt32(17) != 0,
        IsStarred = r.GetInt32(18) != 0,
        HasAttachments = r.GetInt32(19) != 0,
        Size = r.GetInt64(20),
        IsJunk = r.GetInt32(21) != 0
    };

    public async Task SetBodyAsync(long id, string? text, string? html, string? snippet = null)
    {
        await _gate.WaitAsync();
        try
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                UPDATE messages SET body_text=@text, body_html=@html,
                       snippet = CASE WHEN @snippet IS NULL OR @snippet = '' THEN snippet ELSE @snippet END
                WHERE id=@id;
                """;
            cmd.Parameters.AddWithValue("@text", (object?)text ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@html", (object?)html ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@snippet", (object?)snippet ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@id", id);
            await cmd.ExecuteNonQueryAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SetReadAsync(long id, bool read)
    {
        await _gate.WaitAsync();
        try
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "UPDATE messages SET is_read=@read WHERE id=@id;";
            cmd.Parameters.AddWithValue("@read", read ? 1 : 0);
            cmd.Parameters.AddWithValue("@id", id);
            await cmd.ExecuteNonQueryAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SetStarredAsync(long id, bool starred)
    {
        await _gate.WaitAsync();
        try
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "UPDATE messages SET is_starred=@star WHERE id=@id;";
            cmd.Parameters.AddWithValue("@star", starred ? 1 : 0);
            cmd.Parameters.AddWithValue("@id", id);
            await cmd.ExecuteNonQueryAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SetJunkAsync(long id, bool junk)
    {
        await _gate.WaitAsync();
        try
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "UPDATE messages SET is_junk=@junk WHERE id=@id;";
            cmd.Parameters.AddWithValue("@junk", junk ? 1 : 0);
            cmd.Parameters.AddWithValue("@id", id);
            await cmd.ExecuteNonQueryAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DeleteMessageAsync(long id)
    {
        await _gate.WaitAsync();
        try
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "DELETE FROM messages WHERE id=@id;";
            cmd.Parameters.AddWithValue("@id", id);
            await cmd.ExecuteNonQueryAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ClearCacheAsync()
    {
        await _gate.WaitAsync();
        try
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "DELETE FROM messages;";
            await cmd.ExecuteNonQueryAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<Dictionary<int, int>> GetUnreadCountsAsync()
    {
        await _gate.WaitAsync();
        try
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT account_id, COUNT(*) FROM messages WHERE is_read = 0 AND is_junk = 0 GROUP BY account_id;";
            using var r = await cmd.ExecuteReaderAsync();
            var map = new Dictionary<int, int>();
            while (await r.ReadAsync()) map[r.GetInt32(0)] = r.GetInt32(1);
            return map;
        }
        finally
        {
            _gate.Release();
        }
    }

    // ---------------------------------------------------------------- settings

    public async Task<string?> GetSettingAsync(string key)
    {
        await _gate.WaitAsync();
        try
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT value FROM settings WHERE key=@k;";
            cmd.Parameters.AddWithValue("@k", key);
            return await cmd.ExecuteScalarAsync() as string;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SetSettingAsync(string key, string value)
    {
        await _gate.WaitAsync();
        try
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "INSERT INTO settings(key, value) VALUES(@k, @v) ON CONFLICT(key) DO UPDATE SET value=excluded.value;";
            cmd.Parameters.AddWithValue("@k", key);
            cmd.Parameters.AddWithValue("@v", value);
            await cmd.ExecuteNonQueryAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<AppSettings> LoadSettingsAsync()
    {
        var s = new AppSettings();
        s.SyncIntervalMinutes = ParseInt(await GetSettingAsync("syncIntervalMinutes"), s.SyncIntervalMinutes);
        s.FetchLimit = ParseInt(await GetSettingAsync("fetchLimit"), s.FetchLimit);
        s.CacheBodies = ParseBool(await GetSettingAsync("cacheBodies"), s.CacheBodies);
        s.MarkReadOnOpen = ParseBool(await GetSettingAsync("markReadOnOpen"), s.MarkReadOnOpen);
        s.Theme = await GetSettingAsync("theme") ?? s.Theme;
        s.NotifyOnNewMail = ParseBool(await GetSettingAsync("notifyOnNewMail"), s.NotifyOnNewMail);
        s.StartWithWindows = ParseBool(await GetSettingAsync("startWithWindows"), s.StartWithWindows);
        s.CloseToTray = ParseBool(await GetSettingAsync("closeToTray"), s.CloseToTray);
        return s;
    }

    public async Task SaveSettingsAsync(AppSettings s)
    {
        await SetSettingAsync("syncIntervalMinutes", s.SyncIntervalMinutes.ToString());
        await SetSettingAsync("fetchLimit", s.FetchLimit.ToString());
        await SetSettingAsync("cacheBodies", s.CacheBodies ? "1" : "0");
        await SetSettingAsync("markReadOnOpen", s.MarkReadOnOpen ? "1" : "0");
        await SetSettingAsync("theme", s.Theme);
        await SetSettingAsync("notifyOnNewMail", s.NotifyOnNewMail ? "1" : "0");
        await SetSettingAsync("startWithWindows", s.StartWithWindows ? "1" : "0");
        await SetSettingAsync("closeToTray", s.CloseToTray ? "1" : "0");
    }

    private static int ParseInt(string? value, int fallback) => int.TryParse(value, out var v) ? v : fallback;
    private static bool ParseBool(string? value, bool fallback) => value is null ? fallback : value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase);

    private static DateTimeOffset? ParseDate(string? value)
        => DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? d : null;

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync();
        try
        {
            await _conn.CloseAsync();
            await _conn.DisposeAsync();
        }
        finally
        {
            _gate.Release();
            _gate.Dispose();
        }
    }
}


