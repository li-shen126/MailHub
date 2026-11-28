using System;
using Microsoft.Win32;

namespace MailHub.Services;

/// <summary>
/// 开机自启：写 HKCU\Software\Microsoft\Windows\CurrentVersion\Run。
/// 用当前用户注册表，不需要管理员权限，也不会改动系统其它位置。
/// </summary>
public static class StartupService
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "MailHub";

    /// <summary>可执行文件路径；开发时是 bin 下的 MailHub.exe。</summary>
    public static string ExecutablePath
        => Environment.ProcessPath ?? System.IO.Path.Combine(AppContext.BaseDirectory, "MailHub.exe");

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: false);
            var value = key?.GetValue(ValueName) as string;
            return !string.IsNullOrWhiteSpace(value);
        }
        catch (Exception ex)
        {
            AppLog.Error("读取开机自启状态失败", ex);
            return false;
        }
    }

    /// <summary>开启或关闭开机自启，返回是否成功。</summary>
    public static bool SetEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
            if (key is null) return false;

            if (enabled)
            {
                key.SetValue(ValueName, "\"" + ExecutablePath + "\"", RegistryValueKind.String);
                AppLog.Info($"已开启开机自启：{ExecutablePath}");
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
                AppLog.Info("已关闭开机自启");
            }

            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error("写入开机自启失败", ex);
            return false;
        }
    }
}
