namespace MailHub.Models;

/// <summary>本地缓存的一封邮件（摘要 + 按需缓存的正文）。</summary>
public sealed class MailMessageItem : MailHub.ObservableObject
{
    private long _id;
    private int _accountId;
    private string _accountEmail = string.Empty;
    private string _accountColor = "#0078D4";
    private string _accountName = string.Empty;
    private string _folder = "INBOX";
    private uint _uid;
    private string? _messageId;
    private string _subject = string.Empty;
    private string _fromName = string.Empty;
    private string _fromAddress = string.Empty;
    private string _toAddresses = string.Empty;
    private string _ccAddresses = string.Empty;
    private DateTimeOffset _date = DateTimeOffset.Now;
    private string _snippet = string.Empty;
    private string? _bodyText;
    private string? _bodyHtml;
    private bool _isRead;
    private bool _isStarred;
    private bool _isJunk;
    private bool _hasAttachments;
    private long _size;

    public long Id { get => _id; set => SetProperty(ref _id, value); }
    public int AccountId { get => _accountId; set => SetProperty(ref _accountId, value); }
    public string AccountEmail { get => _accountEmail; set => SetProperty(ref _accountEmail, value); }
    public string AccountColor { get => _accountColor; set => SetProperty(ref _accountColor, value); }
    public string AccountName { get => _accountName; set => SetProperty(ref _accountName, value); }
    public string Folder { get => _folder; set => SetProperty(ref _folder, value); }
    public uint Uid { get => _uid; set => SetProperty(ref _uid, value); }
    public string? MessageId { get => _messageId; set => SetProperty(ref _messageId, value); }
    public string Subject { get => _subject; set { if (SetProperty(ref _subject, value)) OnPropertyChanged(nameof(DisplaySubject)); } }
    public string FromName { get => _fromName; set { if (SetProperty(ref _fromName, value)) OnPropertyChanged(nameof(DisplayFrom)); } }
    public string FromAddress { get => _fromAddress; set { if (SetProperty(ref _fromAddress, value)) OnPropertyChanged(nameof(DisplayFrom)); } }
    public string ToAddresses { get => _toAddresses; set => SetProperty(ref _toAddresses, value); }
    public string CcAddresses { get => _ccAddresses; set => SetProperty(ref _ccAddresses, value); }
    public DateTimeOffset Date { get => _date; set { if (SetProperty(ref _date, value)) { OnPropertyChanged(nameof(DateText)); OnPropertyChanged(nameof(DateFullText)); } } }
    public string Snippet { get => _snippet; set => SetProperty(ref _snippet, value); }
    public string? BodyText { get => _bodyText; set { if (SetProperty(ref _bodyText, value)) OnPropertyChanged(nameof(HasBody)); } }
    public string? BodyHtml { get => _bodyHtml; set => SetProperty(ref _bodyHtml, value); }
    public bool IsRead { get => _isRead; set { if (SetProperty(ref _isRead, value)) OnPropertyChanged(nameof(UnreadVisibility)); } }
    public bool IsStarred { get => _isStarred; set => SetProperty(ref _isStarred, value); }

    /// <summary>被标记为垃圾邮件（本地标记，只影响本机视图分组）。</summary>
    public bool IsJunk { get => _isJunk; set { if (SetProperty(ref _isJunk, value)) OnPropertyChanged(nameof(JunkLabel)); } }

    public string JunkLabel => IsJunk ? "移出垃圾" : "标记垃圾";
    public bool HasAttachments { get => _hasAttachments; set => SetProperty(ref _hasAttachments, value); }
    public long Size { get => _size; set => SetProperty(ref _size, value); }

    public bool HasBody => BodyText is not null || BodyHtml is not null;

    public bool UnreadVisibility => !IsRead;

    public string DisplaySubject => string.IsNullOrWhiteSpace(Subject) ? "（无主题）" : Subject;

    public string DisplayFrom => string.IsNullOrWhiteSpace(FromName) ? FromAddress : FromName;

    public string DateText
    {
        get
        {
            var local = Date.ToLocalTime();
            var now = DateTimeOffset.Now;
            if (local.Date == now.Date) return local.ToString("HH:mm");
            if (local.Year == now.Year) return local.ToString("MM-dd");
            return local.ToString("yyyy-MM-dd");
        }
    }

    public string DateFullText => Date.ToLocalTime().ToString("yyyy-MM-dd HH:mm");

    public string RecipientsText => string.IsNullOrWhiteSpace(ToAddresses) ? AccountEmail : ToAddresses;

    /// <summary>正文纯文本：优先 TextBody，否则从 HTML 粗略剥离标签。</summary>
    public string PlainBody => !string.IsNullOrWhiteSpace(BodyText)
        ? BodyText!
        : HtmlText.Strip(BodyHtml);
}
