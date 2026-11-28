using System.Net.Http;
using System.Text.Json;
using MailHub.Models;

namespace MailHub.Services;

/// <summary>一次设备码登录会话：把 user_code 展示给用户，轮询到授权完成。</summary>
public sealed record DeviceCodeSession(
    string DeviceCode,
    string UserCode,
    string VerificationUri,
    string Message,
    int ExpiresInSeconds,
    int IntervalSeconds);

/// <summary>OAuth2 拿到的令牌。</summary>
public sealed record OAuthToken(string AccessToken, string RefreshToken, DateTimeOffset ExpiresAt)
{
    public bool IsExpired => DateTimeOffset.UtcNow >= ExpiresAt.Subtract(TimeSpan.FromMinutes(2));
}

/// <summary>可选的内置公共客户端（都不需要客户端密钥）。</summary>
public sealed record OAuthApp(string Id, string Name, string Tenant, string Note, bool SupportsPersonal);

/// <summary>
/// Microsoft 账号 OAuth2 登录（设备码流程）。
/// Outlook 早在 2022 年就停用了 IMAP 的密码/基本认证，必须走 OAuth2 + XOAUTH2，
/// 否则服务器直接回 "LOGIN command is disabled"。
/// 设备码流程不需要回调地址、不需要客户端密钥，桌面程序最省事。
///
/// 关键限制（实测）：能不能用「个人 Microsoft 账户（outlook.com / hotmail / live）」登录，
/// 取决于是谁注册的客户端。
///   - 只登记了组织账户的应用 → 提示「此应用仅支持工作或学校账户」（AADSTS9002332）。
///   - 微软自家的第一方应用（Office / Azure CLI 等）→ 设备码能出，但个人账户在**同意**阶段被拒：
///     「该应用程序是第一方应用程序，用户不具备同意…（invalid_request）」。
/// 所以个人账户只能用「自己注册的第三方应用」，工作/学校账户可以用内置的第一方应用。
/// </summary>
public static class OAuthService
{
    /// <summary>默认公共客户端：Microsoft Office（第一方，工作/学校账户可用）。</summary>
    public const string DefaultClientId = "d3590ed6-52b3-4102-aeff-aad2292ab01c";

    /// <summary>默认租户端点：common 同时容纳个人与组织账户。</summary>
    public const string DefaultTenant = "common";

    /// <summary>已知的微软第一方公共客户端：个人账户无法同意这些应用。</summary>
    public static bool IsFirstParty(string? clientId)
    {
        if (string.IsNullOrWhiteSpace(clientId)) return false;
        return FirstPartyIds.Contains(clientId.Trim());
    }

    private static readonly HashSet<string> FirstPartyIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "d3590ed6-52b3-4102-aeff-aad2292ab01c", // Microsoft Office
        "04b07795-8ddb-461a-bbee-02f9e1bf7b46", // Azure CLI
        "1950a258-227b-4e31-a9cf-717495945fc2", // Azure PowerShell
        "1b730954-1685-4b74-9bfd-dac224a7b894", // Azure AD PowerShell
        "ab9b8c07-8f02-4f72-87fa-80105867a763", // OneDrive Sync Engine
        "00000002-0000-0ff1-ce00-000000000000"  // Office 365 资源
    };

    /// <summary>内置的公共客户端清单，界面里可以直接切换。</summary>
    public static readonly OAuthApp[] Apps =
    {
        new("d3590ed6-52b3-4102-aeff-aad2292ab01c",
            "Microsoft Office（工作账户）",
            "common",
            "微软第一方应用：工作/学校账户可用；个人 outlook.com 会在同意阶段被拒。",
            SupportsPersonal: false),
        new("04b07795-8ddb-461a-bbee-02f9e1bf7b46",
            "Azure CLI（工作账户）",
            "common",
            "也是第一方应用，同样只适用工作/学校账户。",
            SupportsPersonal: false),
        new("08162f7c-0fd2-4200-a84a-f25a4db0b584",
            "Thunderbird",
            "organizations",
            "只登记了组织账户，个人 outlook.com 会提示「非工作账号」。",
            SupportsPersonal: false)
    };

    /// <summary>IMAP + SMTP 委托权限；offline_access 才能拿到 refresh_token。</summary>
    private const string Scope =
        "offline_access openid profile email " +
        "https://outlook.office.com/IMAP.AccessAsUser.All " +
        "https://outlook.office.com/SMTP.Send";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(40) };

    /// <summary>按账号邮箱缓存访问令牌，避免每次同步都换一次 token。</summary>
    private static readonly Dictionary<string, OAuthToken> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static string ClientIdFor(MailAccount account) =>
        string.IsNullOrWhiteSpace(account.OAuthClientId) ? DefaultClientId : account.OAuthClientId.Trim();

    public static string TenantFor(MailAccount account) => NormalizeTenant(account.OAuthTenant);

    /// <summary>把界面选择（自动/个人/组织）或手填的租户整理成端点用的段。</summary>
    public static string NormalizeTenant(string? tenant)
    {
        if (string.IsNullOrWhiteSpace(tenant)) return DefaultTenant;
        var t = tenant.Trim();
        return t.ToLowerInvariant() switch
        {
            "auto" or "default" or "common" => "common",
            "personal" or "msa" or "consumers" => "consumers",
            "work" or "school" or "org" or "organizations" => "organizations",
            _ => t
        };
    }

    private static string DeviceCodeEndpoint(string tenant) =>
        $"https://login.microsoftonline.com/{NormalizeTenant(tenant)}/oauth2/v2.0/devicecode";

    private static string TokenEndpoint(string tenant) =>
        $"https://login.microsoftonline.com/{NormalizeTenant(tenant)}/oauth2/v2.0/token";

    public static string DescribeTenant(string? tenant) => NormalizeTenant(tenant) switch
    {
        "consumers" => "个人账户（outlook.com / hotmail / live）",
        "organizations" => "工作或学校账户",
        _ => "个人与工作账户（common）"
    };

    /// <summary>第一步：向微软申请设备码。</summary>
    public static async Task<DeviceCodeSession> StartDeviceCodeAsync(string clientId, string? tenant = null,
        CancellationToken ct = default)
    {
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = string.IsNullOrWhiteSpace(clientId) ? DefaultClientId : clientId,
            ["scope"] = Scope
        });

        using var resp = await Http.PostAsync(DeviceCodeEndpoint(tenant ?? DefaultTenant), content, ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            if (body.Contains("9002332", StringComparison.Ordinal) || body.Contains("configured for use", StringComparison.Ordinal))
                throw new InvalidOperationException(
                    "这个应用只登记了组织账户，个人 outlook.com 用不了。\n" +
                    "个人账户请填自己的应用 ID（点「注册应用」，3 步即可），或把账号类型改成「工作或学校账户」。\n" +
                    Describe(body, resp.StatusCode));
            throw new InvalidOperationException(Describe(body, resp.StatusCode));
        }

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        return new DeviceCodeSession(
            DeviceCode: Str(root, "device_code"),
            UserCode: Str(root, "user_code"),
            VerificationUri: Str(root, "verification_uri"),
            Message: Str(root, "message"),
            ExpiresInSeconds: Int(root, "expires_in", 900),
            IntervalSeconds: Math.Max(3, Int(root, "interval", 5)));
    }

    /// <summary>第二步：轮询直到用户完成授权。返回的 refresh_token 要存进账号 secret 列。</summary>
    public static async Task<OAuthToken> WaitForTokenAsync(DeviceCodeSession session, string clientId,
        string? tenant = null, CancellationToken ct = default)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(session.ExpiresInSeconds);
        var interval = session.IntervalSeconds;

        while (DateTimeOffset.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Delay(TimeSpan.FromSeconds(interval), ct).ConfigureAwait(false);

            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
                ["client_id"] = string.IsNullOrWhiteSpace(clientId) ? DefaultClientId : clientId,
                ["device_code"] = session.DeviceCode
            });

            using var resp = await Http.PostAsync(TokenEndpoint(tenant ?? DefaultTenant), content, ct).ConfigureAwait(false);
            var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

            if (resp.IsSuccessStatusCode) return ParseToken(body);

            var error = ErrorCode(body);
            switch (error)
            {
                case "authorization_pending":
                    continue;
                case "slow_down":
                    interval += 5;
                    continue;
                case "expired_token":
                    throw new InvalidOperationException(
                        "这次授权没有被接受（代码也可能过期了）。\n" +
                        "个人 outlook.com 账号不能用内置的微软第一方应用 —— 微软会在同意页拒绝：\n" +
                        "「该应用程序是第一方应用程序，用户不具备同意」。\n" +
                        "请点「注册应用」拿到自己的应用 ID 填进去，再登录一次。");
                case "authorization_declined":
                    throw new InvalidOperationException("你在浏览器里取消了授权。");
                case "unauthorized_client":
                case "invalid_request":
                    throw new InvalidOperationException(
                        "微软不接受这个「应用 + 账号类型」的组合。\n" +
                        "个人账户请填自己的应用 ID（点「注册应用」，3 步即可）；工作/学校账户可以用内置应用。\n" +
                        Describe(body, resp.StatusCode));
                default:
                    throw new InvalidOperationException(Describe(body, resp.StatusCode));
            }
        }

        throw new InvalidOperationException("等待授权超时，请重新点击登录。");
    }

    /// <summary>用 refresh_token 换新的访问令牌（同时刷新 refresh_token）。</summary>
    public static async Task<OAuthToken> RefreshAsync(string clientId, string? tenant, string refreshToken,
        CancellationToken ct = default)
    {
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = string.IsNullOrWhiteSpace(clientId) ? DefaultClientId : clientId,
            ["refresh_token"] = refreshToken,
            ["scope"] = Scope
        });

        using var resp = await Http.PostAsync(TokenEndpoint(tenant ?? DefaultTenant), content, ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            var error = ErrorCode(body);
            if (error is "invalid_grant" or "interaction_required")
                throw new InvalidOperationException("授权已失效，请重新用 Microsoft 账号登录一次。");
            throw new InvalidOperationException(Describe(body, resp.StatusCode));
        }

        return ParseToken(body);
    }

    /// <summary>同步/发信前取一个可用的访问令牌（内存缓存优先，过期则刷新）。</summary>
    public static async Task<OAuthToken> GetTokenAsync(MailAccount account, string refreshToken, CancellationToken ct = default)
    {
        var key = account.Email ?? string.Empty;
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Cache.TryGetValue(key, out var cached) && !cached.IsExpired) return cached;

            if (string.IsNullOrWhiteSpace(refreshToken))
                throw new InvalidOperationException("这个账号还没有完成 Microsoft 授权，请编辑账号点一次登录。");

            var token = await RefreshAsync(ClientIdFor(account), TenantFor(account), refreshToken, ct).ConfigureAwait(false);
            Cache[key] = token;
            return token;
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>账号改了密码/重新授权后清掉缓存。</summary>
    public static void Invalidate(string email)
    {
        if (!string.IsNullOrEmpty(email)) Cache.Remove(email);
    }

    private static OAuthToken ParseToken(string body)
    {
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        var access = Str(root, "access_token");
        var refresh = Str(root, "refresh_token");
        var expiresIn = Int(root, "expires_in", 3600);
        return new OAuthToken(access, refresh, DateTimeOffset.UtcNow.AddSeconds(expiresIn));
    }

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty : string.Empty;

    private static int Int(JsonElement e, string name, int fallback) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : fallback;

    private static string ErrorCode(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return Str(doc.RootElement, "error");
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string Describe(string body, System.Net.HttpStatusCode status)
    {
        var code = ErrorCode(body);
        var desc = string.Empty;
        try
        {
            using var doc = JsonDocument.Parse(body);
            desc = Str(doc.RootElement, "error_description");
        }
        catch
        {
            // 不是 JSON，直接把原文带出去
        }

        var text = string.IsNullOrWhiteSpace(desc) ? body : desc;
        if (text.Length > 240) text = text[..240] + "…";
        return $"Microsoft 授权失败（{(int)status} {code}）：{text}";
    }
}
