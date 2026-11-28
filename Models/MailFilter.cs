using System.Net;
using System.Text.RegularExpressions;

namespace MailHub;

public enum MailListKind
{
    All,
    Unread,
    Starred,
    Junk,
    Account
}

/// <summary>本地邮件的查询条件。</summary>
public sealed class MailFilter
{
    public MailListKind Kind { get; init; } = MailListKind.All;
    public int AccountId { get; init; }
    public string? Search { get; init; }
    public int Limit { get; init; } = 300;

    public static MailFilter All(int limit = 300) => new() { Kind = MailListKind.All, Limit = limit };
    public static MailFilter Unread(int limit = 300) => new() { Kind = MailListKind.Unread, Limit = limit };
    public static MailFilter Starred(int limit = 300) => new() { Kind = MailListKind.Starred, Limit = limit };
    public static MailFilter Junk(int limit = 300) => new() { Kind = MailListKind.Junk, Limit = limit };
    public static MailFilter ForAccount(int accountId, int limit = 300) => new() { Kind = MailListKind.Account, AccountId = accountId, Limit = limit };
}

/// <summary>极简 HTML → 纯文本工具（只在没有 text/plain 正文时兜底）。</summary>
public static class HtmlText
{
    private static readonly Regex ScriptStyle = new(@"<(script|style)[^>]*>.*?</\1>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex Tags = new("<[^>]+>", RegexOptions.Compiled);
    private static readonly Regex BlankLines = new(@"(\r?\n){3,}", RegexOptions.Compiled);

    public static string Strip(string? html)
    {
        if (string.IsNullOrWhiteSpace(html)) return string.Empty;
        var s = ScriptStyle.Replace(html, string.Empty);
        s = s.Replace("<br>", "\n", StringComparison.OrdinalIgnoreCase)
             .Replace("<br/>", "\n", StringComparison.OrdinalIgnoreCase)
             .Replace("<br />", "\n", StringComparison.OrdinalIgnoreCase)
             .Replace("</p>", "\n\n", StringComparison.OrdinalIgnoreCase)
             .Replace("</div>", "\n", StringComparison.OrdinalIgnoreCase)
             .Replace("</tr>", "\n", StringComparison.OrdinalIgnoreCase);
        s = Tags.Replace(s, string.Empty);
        s = WebUtility.HtmlDecode(s);
        s = s.Replace("\u00a0", " ");
        s = BlankLines.Replace(s, "\n\n");
        return s.Trim();
    }

    public static string Snippet(string? text, int max = 160)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var line = Regex.Replace(text, @"\s+", " ").Trim();
        return line.Length <= max ? line : line[..max] + "…";
    }
}
