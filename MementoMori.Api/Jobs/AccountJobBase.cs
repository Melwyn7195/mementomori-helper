using Quartz;
using MementoMori.Api.Services;
using MementoMori.Api.Infrastructure;

namespace MementoMori.Api.Jobs;

/// <summary>
/// 基础 Job 类，提供通用的账户获取逻辑
/// </summary>
public abstract class AccountJobBase : IJob
{
    protected readonly AccountManager AccountManager;
    protected readonly ILogger Logger;
    protected readonly IServiceProvider ServiceProvider;

    protected AccountJobBase(AccountManager accountManager, ILogger logger, IServiceProvider serviceProvider)
    {
        AccountManager = accountManager;
        Logger = logger;
        ServiceProvider = serviceProvider;
    }

    public async Task Execute(IJobExecutionContext context)
    {
        var userId = context.MergedJobDataMap.GetLongValue("userId");
        if (userId <= 0)
        {
            Logger.LogWarning("Job {JobKey} executed without valid userId", context.JobDetail.Key);
            return;
        }

        if (!await AccountManager.AccountExistsAsync(userId))
        {
            Logger.LogWarning("Account {UserId} not found in database; unregistering orphaned jobs and skipping {JobType}", userId, GetType().Name);
            await ServiceProvider.GetRequiredService<JobManagerService>().UnregisterJobsAsync(userId);
            return;
        }

        var jobLogger = ServiceProvider.GetRequiredService<JobLogger>();
        var tracker = ServiceProvider.GetRequiredService<AutomationExecutionTracker>();

        var jobType = GetType().Name;
        var displayName = !string.IsNullOrWhiteSpace(context.JobDetail.Description)
            ? context.JobDetail.Description
            : jobType;
        var source = jobType == nameof(Autopilot.AutopilotJob)
            ? "Autopilot"
            : (context.Trigger.Key.Name.Contains("trigger") ? "Scheduled" : "Manual");

        using var run = tracker.BeginExecution(userId, jobType, displayName, source, context.CancellationToken);

        try
        {
            // 1. 获取账户上下文
            var accountContext = await AccountManager.GetOrCreateAsync(userId);
            run.Token.ThrowIfCancellationRequested();

            // 2. 随机抖动 (Jitter) - 仅针对定时触发的任务，手动触发的可以不抖动
            if (context.Trigger.Key.Name.Contains("trigger"))
            {
                await RandomJitterAsync(userId, jobLogger, tracker, run);
            }

            // 3. 确保已登录（如果没有有效 Session 则尝试静默登录）
            await EnsureLoggedInAsync(accountContext, jobLogger, tracker, run);

            // 4. 执行业务逻辑
            await ExecuteAsync(context, accountContext);
        }
        catch (OperationCanceledException)
        {
            Logger.LogInformation("Job {JobType} for user {UserId} stopped.", jobType, userId);
            await jobLogger.LogAsync(userId, $"{displayName} stopped.", "Warning");
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Error executing job {JobType} for user {UserId}", jobType, userId);
            await jobLogger.LogAsync(userId, Text.T("JobExecutionError", ex.Message), "Error");
        }
    }

    protected virtual async Task RandomJitterAsync(
        long userId,
        JobLogger jobLogger,
        AutomationExecutionTracker tracker,
        AutomationExecutionTracker.TrackedExecution run)
    {
        var random = new Random();
        var delaySeconds = random.Next(5, 31); // 5-30秒随机，避免并发峰值
        Logger.LogInformation("Job {JobType} for user {UserId} will start after jitter delay of {Delay}s", GetType().Name, userId, delaySeconds);
        tracker.UpdateStep(run.ExecutionId, userId, null, $"Waiting before start ({delaySeconds}s)...");
        await Task.Delay(TimeSpan.FromSeconds(delaySeconds), run.Token);
    }

    protected virtual async Task EnsureLoggedInAsync(
        AccountContext accountContext,
        JobLogger jobLogger,
        AutomationExecutionTracker tracker,
        AutomationExecutionTracker.TrackedExecution run)
    {
        run.Token.ThrowIfCancellationRequested();

        if (accountContext.AccountInfo.IsLoggedIn
            && accountContext.TimeManager.IsInitialized
            && accountContext.LastLoginServerDay == accountContext.TimeManager.GetServerGameDay())
        {
            return;
        }

        var userId = accountContext.AccountInfo.UserId;
        var isNewDayRefresh = accountContext.AccountInfo.IsLoggedIn;
        if (isNewDayRefresh)
        {
            Logger.LogInformation(
                "Job {JobType} for user {UserId} detected new server day after 04:00 reset (lastLoginDay={LastDay}, currentDay={CurrentDay}); refreshing game session",
                GetType().Name,
                userId,
                accountContext.LastLoginServerDay,
                accountContext.TimeManager.IsInitialized ? accountContext.TimeManager.GetServerGameDay() : null);
            await jobLogger.LogAsync(userId, "New server day after 04:00 reset — refreshing game session...");
        }
        else
        {
            Logger.LogInformation("Job {JobType} for user {UserId} triggered auto-login", GetType().Name, userId);
            await jobLogger.LogAsync(userId, Text.T("JobLoginExpiredRelogin"));
        }

        tracker.UpdateStep(run.ExecutionId, userId, null, "Logging in...");

        using var scope = ServiceProvider.CreateScope();
        var accountService = scope.ServiceProvider.GetRequiredService<AccountService>();
        
        var loginResp = await accountService.EnsureFreshSessionForCurrentDayAsync(
            userId,
            forceRelogin: false,
            cancellationToken: run.Token);
        run.Token.ThrowIfCancellationRequested();
        
        if (loginResp != null && !loginResp.Success)
        {
            throw new Exception(Text.T("JobReloginFailed", loginResp.Message));
        }

        if (loginResp != null && loginResp.Success)
        {
            await jobLogger.LogAsync(userId, Text.T("JobReloginSucceeded"));
        }
    }

    protected abstract Task ExecuteAsync(IJobExecutionContext context, AccountContext accountContext);
}
