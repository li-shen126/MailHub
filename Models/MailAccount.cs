using MailHub;

namespace MailHub.Models;

/// <summary>一个邮箱账号（IMAP 收件 + SMTP 发件）。密码不明文落库，用 DPAPI 加密后存 secret 列。</summary>
public sealed class MailAccount : ObservableObject
{
    private int _id;
    private string _email = string.Empty;
    private string _displayName = string.Empty;
    private string _provider = "custom";
    private string _imapHost = string.Empty;
    private int _imapPort = 993;
    private string _imapSecurity = "ssl";
    private string _smtpHost = string.Empty;
    private int _smtpPort = 465;
    private string _smtpSecurity = "ssl";
    private string _userName = string.Empty;
    private string _color = "#0078D4";
    private DateTimeOffset? _lastSyncAt;
    private string? _lastError;
    private bool _enabled = true;
    private int _unreadCount;
    private string _authKind = "password";
    private string _oauthClientId = string.Empty;
    private string _oauthTenant = "common";

    public int Id { get => _id; set => SetProperty(ref _id, value); }
    public string Email { get => _email; set { if (SetProperty(ref _email, value)) OnPropertyChanged(nameof(Initials)); } }
    public string DisplayName { get => _displayName; set { if (SetProperty(ref _displayName, value)) { OnPropertyChanged(nameof(Title)); OnPropertyChanged(nameof(Initials)); } } }
    public string Provider { get => _provider; set => SetProperty(ref _provider, value); }
    public string ImapHost { get => _imapHost; set => SetProperty(ref _imapHost, value); }
    public int ImapPort { get => _imapPort; set => SetProperty(ref _imapPort, value); }
    public string ImapSecurity { get => _imapSecurity; set => SetProperty(ref _imapSecurity, value); }
    public string SmtpHost { get => _smtpHost; set => SetProperty(ref _smtpHost, value); }
    public int SmtpPort { get => _smtpPort; set => SetProperty(ref _smtpPort, value); }
    public string SmtpSecurity { get => _smtpSecurity; set => SetProperty(ref _smtpSecurity, value); }
    public string UserName { get => _userName; set => SetProperty(ref _userName, value); }
    public string Color { get => _color; set => SetProperty(ref _color, value); }
    public DateTimeOffset? LastSyncAt { get => _lastSyncAt; set { if (SetProperty(ref _lastSyncAt, value)) OnPropertyChanged(nameof(StatusText)); } }
    public string? LastError { get => _lastError; set { if (SetProperty(ref _lastError, value)) OnPropertyChanged(nameof(StatusText)); } }
    public bool Enabled { get => _enabled; set => SetProperty(ref _enabled, value); }
    public int UnreadCount { get => _unreadCount; set { if (SetProperty(ref _unreadCount, value)) OnPropertyChanged(nameof(HasUnread)); } }

    /// <summary>认证方式："password"（密码/授权码）或 "oauth2"（OAuth2 授权，Outlook 必需）。</summary>
    public string AuthKind
    {
        get => _authKind;
        set { if (SetProperty(ref _authKind, string.IsNullOrWhiteSpace(value) ? "password" : value)) OnPropertyChanged(nameof(IsOAuth)); }
    }

    /// <summary>OAuth2 用的应用 ID；留空则用内置公共客户端 ID。</summary>
    public string OAuthClientId { get => _oauthClientId; set => SetProperty(ref _oauthClientId, value ?? string.Empty); }

    /// <summary>OAuth2 的租户端点：common（默认）/ consumers（个人）/ organizations（工作或学校）。</summary>
    public string OAuthTenant { get => _oauthTenant; set => SetProperty(ref _oauthTenant, string.IsNullOrWhiteSpace(value) ? "common" : value); }

    public bool IsOAuth => string.Equals(AuthKind, "oauth2", StringComparison.OrdinalIgnoreCase);

    public string Title => string.IsNullOrWhiteSpace(DisplayName) ? Email : DisplayName;

    public string Initials
    {
        get
        {
            var source = string.IsNullOrWhiteSpace(DisplayName) ? Email : DisplayName;
            if (string.IsNullOrWhiteSpace(source)) return "?";
            var chars = source.Trim().Where(char.IsLetterOrDigit).Take(2).ToArray();
            return chars.Length == 0 ? "?" : new string(chars).ToUpperInvariant();
        }
    }

    public bool HasUnread => UnreadCount > 0;

    public string StatusText => LastError is { Length: > 0 }
        ? "同步失败：" + LastError
        : LastSyncAt is null ? "尚未同步" : "上次同步 " + LastSyncAt.Value.ToLocalTime().ToString("MM-dd HH:mm");

    public string ServerSummary => $"IMAP {ImapHost}:{ImapPort} · SMTP {SmtpHost}:{SmtpPort}";

    public MailAccount Clone() => (MailAccount)MemberwiseClone();
}
