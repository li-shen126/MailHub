using System.Globalization;
using MailHub.Models;

namespace MailHub.Services;

/// <summary>
/// 演示模式：往本地库里写入一组假的账号与邮件，方便在没有真实邮箱的情况下预览界面。
/// 所有演示账号的邮箱都以 <c>@mailhub.demo</c> 结尾，清除时按这个后缀识别。
/// 演示账号 <c>Enabled = false</c>，因此永远不会去连服务器。
/// </summary>
public static class DemoDataService
{
    public const string DemoDomain = "@mailhub.demo";

    private sealed record DemoAccount(string Email, string DisplayName, string ImapHost, string SmtpHost, string Color);

    private sealed record DemoMessage(
        string Account,
        string Subject,
        string FromName,
        string FromAddress,
        TimeSpan Age,
        string Snippet,
        string Body,
        bool IsRead = false,
        bool IsStarred = false,
        bool HasAttachments = false,
        bool IsJunk = false);

    private static readonly DemoAccount[] Accounts =
    {
        new("demo" + DemoDomain, "个人邮箱", "imap.example.com", "smtp.example.com", "#0078D4"),
        new("work" + DemoDomain, "工作邮箱", "imap.example.com", "smtp.example.com", "#8764B8"),
        new("notify" + DemoDomain, "通知订阅", "imap.example.com", "smtp.example.com", "#107C10"),
    };

    private static DemoMessage[] BuildMessages() => new[]
    {
        new DemoMessage(
            "work" + DemoDomain,
            "Q4 产品路线图评审会议纪要",
            "林晨",
            "chen.lin@example.com",
            TimeSpan.FromMinutes(25),
            "会议决定了三个方向的优先级，附件是评审后会更新的一版路线图…",
            """
            各位好，

            今天的产品路线图评审会已经结束，简单同步一下结论：

            1. MailHub 的多账号聚合能力作为 Q4 的核心目标，优先保证同步稳定性与阅读体验；
            2. 富文本撰写排在第二优先级，先做纯文本 + 基础 HTML；
            3. 规则过滤与自动归类放到下个季度评估。

            附件是会后更新的一版路线图，如果有异议请在周四前回复我。
            下一次评审安排在两周后的周一上午十点。

            林晨
            """,
            IsStarred: true, HasAttachments: true),

        new DemoMessage(
            "demo" + DemoDomain,
            "你的订阅即将续费",
            "Streaming Service",
            "no-reply@example.com",
            TimeSpan.FromHours(2),
            "你的年度订阅将于 12 月 3 日自动续费，如需变更请前往账户设置…",
            """
            你好，

            你的年度订阅将于 2026 年 12 月 3 日自动续费，扣款金额以账单页面显示为准。

            如果希望更换套餐或关闭自动续费，请在续费日前进入账户设置进行调整。
            续费成功后我们会再发一封确认邮件。

            此邮件由系统自动发送，请勿直接回复。
            """),

        new DemoMessage(
            "notify" + DemoDomain,
            "构建 #2481 通过",
            "CI Bot",
            "ci@example.com",
            TimeSpan.FromHours(5),
            "main 分支构建通过，耗时 3 分 12 秒，产物已上传…",
            """
            Build #2481 (main)
            状态: 通过
            耗时: 3m12s
            变更: 7 个文件, +236 / -41

            产物已上传到构建缓存，保留 30 天。
            """,
            IsRead: true),

        new DemoMessage(
            "demo" + DemoDomain,
            "周末骑行路线确认",
            "王煦",
            "xu.wang@example.com",
            TimeSpan.FromHours(25),
            "周六早上七点半老地方集合，全程约六十五公里，记得带头灯…",
            """
            周六早上七点半老地方集合，路线走北岸绿道往返，全程大概六十五公里。

            注意事项：
            - 记得带头灯和备用内胎；
            - 中途在十八公里处的补给点休息二十分钟；
            - 如果下雨顺延到周日同一时间。

            收到请回个话。
            """,
            IsStarred: true),

        new DemoMessage(
            "work" + DemoDomain,
            "关于数据库迁移窗口的确认",
            "赵敏",
            "min.zhao@example.com",
            TimeSpan.FromHours(28),
            "迁移窗口定在本周六凌晨两点到四点，需要你确认回滚方案…",
            """
            迁移窗口初步定在本周六凌晨 02:00 - 04:00，预计停机 40 分钟。

            需要你确认两件事：
            1. 回滚方案是否已经演练过；
            2. 迁移后旧库是否保留 72 小时只读。

            确认后我发正式变更单。
            """,
            HasAttachments: true),

        new DemoMessage(
            "demo" + DemoDomain,
            "发票已开具",
            "财务中心",
            "billing@example.com",
            TimeSpan.FromHours(48),
            "你的报销发票已开具，电子发票见附件…",
            """
            你的报销申请已完成审核，电子发票随邮件附上，请查收并妥善保管。
            如需纸质发票，请在五个工作日内回复本邮件。
            """,
            IsRead: true, HasAttachments: true),

        new DemoMessage(
            "notify" + DemoDomain,
            "本周产品更新：多账号聚合与离线阅读",
            "MailHub 团队",
            "news@example.com",
            TimeSpan.FromHours(72),
            "本周我们上线了统一收件箱、离线正文缓存和 Mica 材质…",
            """
            本周更新内容：

            · 统一收件箱：所有账号的邮件按时间合并展示；
            · 离线阅读：正文缓存到本地，断网也能看；
            · 界面：跟随 Windows 11 的 Mica 材质与深浅色。

            欢迎在设置里调整同步间隔与拉取数量。
            """,
            IsRead: true),

        new DemoMessage(
            "work" + DemoDomain,
            "季度绩效面谈安排",
            "HR",
            "hr@example.com",
            TimeSpan.FromHours(96),
            "面谈安排在下周三下午，请提前填写自评表…",
            """
            本季度绩效面谈安排在下周三 14:00 - 16:00，会议室 B302。

            请在面谈前完成自评表填写，并把本季度的关键产出整理成两页以内。
            """,
            IsRead: true),

        // 两封演示用垃圾邮件：进入「垃圾邮件」视图
        new DemoMessage(
            "demo" + DemoDomain,
            "恭喜您获得年度抽奖资格，点击领取",
            "Lucky Prize Center",
            "winner@prize-center.example",
            TimeSpan.FromHours(7),
            "您的邮箱被抽中，48 小时内点击链接填写信息即可领取奖品…",
            """
            Dear user,

            Your mailbox has been selected for our annual prize.
            Click the link within 48 hours and fill in your information to claim it.

            这是一封典型的钓鱼邮件示例 —— 在 MailHub 里它被放进「垃圾邮件」视图，
            不会出现在统一收件箱。
            """,
            IsJunk: true),

        new DemoMessage(
            "demo" + DemoDomain,
            "发票代开 · 低税率 · 长期有效",
            "票据服务",
            "invoice@ad.example",
            TimeSpan.FromHours(30),
            "各类发票代开，价格优惠，长期有效，详情回复本邮件…",
            """
            各类发票代开，价格优惠，长期有效。

            详情请回复本邮件，或联系页面上的联系方式。

            （演示数据：这条被标记为垃圾邮件。）
            """,
            IsRead: true, IsJunk: true),
    };

    public static bool IsDemoAccount(MailAccount account)
        => account.Email.EndsWith(DemoDomain, StringComparison.OrdinalIgnoreCase);

    public static async Task<bool> HasDemoAsync()
        => (await AppServices.Db.GetAccountsAsync()).Any(IsDemoAccount);

    /// <summary>写入演示数据（先清掉旧的演示数据），返回写入的邮件条数。</summary>
    public static async Task<int> SeedAsync()
    {
        await ClearAsync();

        var ids = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var demo in Accounts)
        {
            var account = new MailAccount
            {
                Email = demo.Email,
                DisplayName = demo.DisplayName,
                Provider = "custom",
                ImapHost = demo.ImapHost,
                ImapPort = 993,
                ImapSecurity = "ssl",
                SmtpHost = demo.SmtpHost,
                SmtpPort = 465,
                SmtpSecurity = "ssl",
                UserName = demo.Email,
                Color = demo.Color,
                Enabled = false,
            };
            ids[demo.Email] = await AppServices.Db.InsertAccountAsync(account, null);
            await AppServices.Db.SetSyncStatusAsync(ids[demo.Email], DateTimeOffset.Now, null);
        }

        var now = DateTimeOffset.Now;
        var written = 0;
        foreach (var group in BuildMessages().GroupBy(m => m.Account))
        {
            if (!ids.TryGetValue(group.Key, out var accountId)) continue;

            var items = new List<MailMessageItem>();
            foreach (var m in group)
            {
                var date = now - m.Age;
                items.Add(new MailMessageItem
                {
                    AccountId = accountId,
                    AccountEmail = group.Key,
                    Folder = "INBOX",
                    Uid = (uint)(1000 + written++),
                    MessageId = $"<demo-{Guid.NewGuid():N}@mailhub.demo>",
                    Subject = m.Subject,
                    FromName = m.FromName,
                    FromAddress = m.FromAddress,
                    ToAddresses = group.Key,
                    Date = date,
                    Snippet = m.Snippet,
                    BodyText = m.Body,
                    IsRead = m.IsRead,
                    IsStarred = m.IsStarred,
                    HasAttachments = m.HasAttachments,
                    Size = m.Body.Length * 2,
                });
            }

            await AppServices.Db.UpsertMessagesAsync(accountId, "INBOX", items);

            // Upsert 之后 Id 已回填，这里再补垃圾标记
            foreach (var (item, msg) in items.Zip(group))
            {
                if (msg.IsJunk && item.Id > 0) await AppServices.Db.SetJunkAsync(item.Id, true);
            }
        }

        AppLog.Info($"演示模式已开启：{Accounts.Length} 个账号，{written} 封邮件");
        return written;
    }

    /// <summary>清掉所有演示账号（邮件随外键级联删除），返回删除的账号数。</summary>
    public static async Task<int> ClearAsync()
    {
        var removed = 0;
        foreach (var account in (await AppServices.Db.GetAccountsAsync()).Where(IsDemoAccount))
        {
            await AppServices.Db.DeleteAccountAsync(account.Id);
            removed++;
        }

        if (removed > 0) AppLog.Info($"演示模式已关闭：删除 {removed} 个演示账号");
        return removed;
    }

    public static string DescribeState(bool active) => active
        ? $"演示模式已开启：{Accounts.Length} 个假账号、{BuildMessages().Length} 封邮件（其中 2 封在「垃圾邮件」里），不会连接任何服务器。"
        : "开启后会写入 3 个假账号和 10 封假邮件（含 2 封垃圾邮件），用来预览界面；关闭会立即删除它们，真实账号不受影响。";
}
