using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MailHub.Models;

namespace MailHub.Services;

public sealed class SyncSummary
{
    public int NewMessages { get; set; }
    public int Failed { get; set; }
    public int Accounts { get; set; }
    public string? LastError { get; set; }
}

/// <summary>统一的同步入口：串行执行，避免同一账号被并发同步。</summary>
public sealed class SyncCoordinator
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public bool IsRunning { get; private set; }

    public event EventHandler? Started;
    public event EventHandler<SyncSummary>? Finished;

    /// <summary>同步全部启用的账号。</summary>
    public async Task<SyncSummary> SyncAllAsync(CancellationToken cancellationToken = default)
    {
        var accounts = (await AppServices.Db.GetAccountsAsync()).Where(a => a.Enabled).ToList();
        return await RunAsync(accounts, cancellationToken);
    }

    /// <summary>只同步一个账号。</summary>
    public async Task<SyncSummary> SyncOneAsync(MailAccount account, CancellationToken cancellationToken = default)
        => await RunAsync(new List<MailAccount> { account }, cancellationToken);

    private async Task<SyncSummary> RunAsync(IReadOnlyList<MailAccount> targets, CancellationToken cancellationToken)
    {
        var summary = new SyncSummary();
        if (!await _gate.WaitAsync(0, cancellationToken))
        {
            return summary;
        }

        IsRunning = true;
        AppServices.Post(() => Started?.Invoke(this, EventArgs.Empty));
        try
        {
            var settings = AppServices.Settings;

            foreach (var account in targets)
            {
                cancellationToken.ThrowIfCancellationRequested();
                summary.Accounts++;
                try
                {
                    var password = await AppServices.GetPasswordAsync(account);
                    var result = await AppServices.Imap.SyncAccountAsync(account, password, settings.FetchLimit,
                        settings.CacheBodies, cancellationToken);

                    if (result.Ok)
                    {
                        summary.NewMessages += result.NewCount;
                        await AppServices.Db.SetSyncStatusAsync(account.Id, DateTimeOffset.Now, null);
                    }
                    else
                    {
                        summary.Failed++;
                        summary.LastError = result.Error;
                        await AppServices.Db.SetSyncStatusAsync(account.Id, account.LastSyncAt, result.Error);
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    summary.Failed++;
                    summary.LastError = ex.Message;
                    AppLog.Error("账号同步失败 " + account.Email, ex);
                    await AppServices.Db.SetSyncStatusAsync(account.Id, account.LastSyncAt, ex.Message);
                }
            }

            var all = await AppServices.Db.GetAccountsAsync();
            await AppServices.RefreshUnreadCountsAsync(all);

            if (summary.NewMessages > 0 && AppServices.Settings.NotifyOnNewMail)
            {
                await NotifyNewMailAsync(summary);
            }
        }
        finally
        {
            IsRunning = false;
            _gate.Release();
            AppServices.Post(() =>
            {
                AppServices.RaiseAccountsChanged();
                AppServices.RaiseMessagesChanged();
                Finished?.Invoke(this, summary);
            });
        }

        return summary;
    }

    /// <summary>用最新一封邮件的内容拼一条通知。</summary>
    private static async Task NotifyNewMailAsync(SyncSummary summary)
    {
        try
        {
            var latest = (await AppServices.Db.QueryMessagesAsync(MailFilter.All(limit: 1))).FirstOrDefault();
            NotificationService.ShowNewMail(summary.NewMessages, latest?.DisplayFrom, latest?.DisplaySubject);
        }
        catch (Exception ex)
        {
            AppLog.Error("准备新邮件通知失败", ex);
        }
    }
}
