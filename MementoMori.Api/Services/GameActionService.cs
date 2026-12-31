using MementoMori.Api.Infrastructure;
using MementoMori.Api.Handlers;
using MementoMori.Api.Handlers.LocalRaid;
using MementoMori.Api.Models;
using MementoMori.Ortega.Share.Data.ApiInterface.User;

namespace MementoMori.Api.Services;

public enum SingleActionResult
{
    NotFound,
    Completed,
    Stopped
}

/// <summary>
/// 游戏业务动作服务 - 协调各种 Handler 的执行
/// </summary>
[RegisterSingleton]
[AutoConstructor]
public partial class GameActionService
{
    private readonly ILogger<GameActionService> _logger;
    private readonly AccountManager _accountManager;
    private readonly JobLogger _jobLogger;
    private readonly IServiceProvider _serviceProvider;
    private readonly ActionExecutor _executor;
    private readonly PlayerSettingService _settingService;
    private readonly AutomationExecutionTracker _executionTracker;

    /// <summary>
    /// 只执行一个动作 (界面上单独点运行); 不存在的 key 返回 NotFound
    /// </summary>
    public async Task<SingleActionResult> ExecuteSingleActionAsync(long userId, string actionKey)
    {
        string displayName;
        IGameActionHandler? handler = null;

        if (actionKey == nameof(Jobs.DailyJob))
        {
            displayName = Text.T("JobDescDaily");
        }
        else if (actionKey == nameof(Jobs.HourlyJob))
        {
            displayName = Text.T("JobDescHourly");
        }
        else
        {
            var metadata = GameActionRegistry.GetMetadata(actionKey);
            if (metadata == null || _serviceProvider.GetService(metadata.HandlerType) is not IGameActionHandler resolved)
            {
                return SingleActionResult.NotFound;
            }
            handler = resolved;
            displayName = handler.ActionName;
        }

        using var run = _executionTracker.BeginExecution(userId, actionKey, displayName, "Manual");
        try
        {
            if (actionKey == nameof(Jobs.DailyJob))
            {
                await ExecuteDailyActionAsync(userId, run.Token);
            }
            else if (actionKey == nameof(Jobs.HourlyJob))
            {
                await ExecuteHourlyActionAsync(userId, run.Token);
            }
            else
            {
                var context = await _accountManager.GetOrCreateAsync(userId);
                await _executor.ExecuteActionsAsync(context, new[] { handler! }, run.Token);
            }

            return run.Token.IsCancellationRequested ? SingleActionResult.Stopped : SingleActionResult.Completed;
        }
        catch (OperationCanceledException) when (run.Token.IsCancellationRequested)
        {
            await _jobLogger.LogAsync(userId, $"{displayName} stopped.", "Warning");
            return SingleActionResult.Stopped;
        }
    }

    /// <summary>
    /// 执行所有每日自动化任务（DailyJob 使用）
    /// </summary>
    public async Task ExecuteDailyActionAsync(long userId, CancellationToken cancellationToken = default)
    {
        var context = await _accountManager.GetOrCreateAsync(userId);
        if (context.AccountInfo.IsLoggedIn)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var refreshedViaRelogin = false;
            if (context.TimeManager.IsInitialized
                && context.LastLoginServerDay != context.TimeManager.GetServerGameDay())
            {
                using var scope = _serviceProvider.CreateScope();
                var accountService = scope.ServiceProvider.GetRequiredService<AccountService>();
                var loginResp = await accountService.EnsureFreshSessionForCurrentDayAsync(
                    userId,
                    forceRelogin: false,
                    cancellationToken: cancellationToken);
                refreshedViaRelogin = loginResp is { Success: true };
            }

            if (!refreshedViaRelogin)
            {
                try
                {
                    await context.NetworkManager.SendRequest<GetUserDataRequest, GetUserDataResponse>(new GetUserDataRequest());
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to refresh user data before daily actions for user {UserId}", userId);
                }
            }
        }

        var autoJobConfig = await _settingService.GetAutoJobSettingsAsync(userId);
        await _jobLogger.LogAsync(userId, Text.T("JobFullRunStarting"));

        var handlers = new List<IGameActionHandler>();
        var disabledActions = autoJobConfig.DisabledDailyActions ?? new List<string>();

        foreach (var actionKey in GameActionRegistry.DefaultDailyActionKeys)
        {
            if (disabledActions.Contains(actionKey))
            {
                continue;
            }

            var metadata = GameActionRegistry.GetMetadata(actionKey);
            if (metadata == null) continue;
            if (_serviceProvider.GetService(metadata.HandlerType) is IGameActionHandler handler)
            {
                handlers.Add(handler);
            }
        }

        await _executor.ExecuteActionsAsync(context, handlers, cancellationToken);

        await _jobLogger.LogAsync(userId, Text.T("JobFullRunDone"));
    }

    /// <summary>
    /// 执行每小时自动化任务（HourlyJob 使用的轻量版本）
    /// </summary>
    public async Task ExecuteHourlyActionAsync(long userId, CancellationToken cancellationToken = default)
    {
        var context = await _accountManager.GetOrCreateAsync(userId);
        var autoJobConfig = await _settingService.GetAutoJobSettingsAsync(userId);
        await _jobLogger.LogAsync(userId, Text.T("JobHourlyRunStarting"));

        var handlers = new List<IGameActionHandler>();
        var disabledActions = autoJobConfig.DisabledHourlyActions ?? new List<string>();

        foreach (var actionKey in GameActionRegistry.DefaultHourlyActionKeys)
        {
            if (disabledActions.Contains(actionKey))
            {
                continue;
            }

            var metadata = GameActionRegistry.GetMetadata(actionKey);
            if (metadata == null) continue;
            if (_serviceProvider.GetService(metadata.HandlerType) is IGameActionHandler handler)
            {
                handlers.Add(handler);
            }
        }

        await _executor.ExecuteActionsAsync(context, handlers, cancellationToken);

        await _jobLogger.LogAsync(userId, Text.T("JobHourlyRunDone"));
    }

    /// <summary>
    /// 仅执行自动购买商店
    /// </summary>
    public async Task AutoBuyShopItemAsync(long userId)
    {
        var context = await _accountManager.GetOrCreateAsync(userId);
        var handler = _serviceProvider.GetRequiredService<ShopAutoBuyHandler>();

        await _executor.ExecuteActionsAsync(context, [handler]);
    }

    /// <summary>
    /// 仅执行自动更换圣装目标
    /// </summary>
    public async Task AutoSetGachaRelicAsync(long userId)
    {
        var context = await _accountManager.GetOrCreateAsync(userId);
        var handler = _serviceProvider.GetRequiredService<GachaRelicChangeHandler>();

        await _executor.ExecuteActionsAsync(context, [handler]);
    }

    /// <summary>
    /// 仅执行自动抽取圣装
    /// </summary>
    public async Task AutoDrawGachaRelicAsync(long userId)
    {
        var context = await _accountManager.GetOrCreateAsync(userId);
        var handler = _serviceProvider.GetRequiredService<GachaRelicDrawHandler>();

        await _executor.ExecuteActionsAsync(context, [handler]);
    }

    /// <summary>
    /// 仅执行自动开启公会副本
    /// </summary>
    public async Task OpenGuildRaidAsync(long userId)
    {
        var context = await _accountManager.GetOrCreateAsync(userId);
        var handler = _serviceProvider.GetRequiredService<GuildRaidOpenHandler>();

        await _executor.ExecuteActionsAsync(context, [handler]);
    }

    /// <summary>
    /// 仅执行自动传奇竞技场对战
    /// </summary>
    public async Task AutoLegendLeagueAsync(long userId)
    {
        var context = await _accountManager.GetOrCreateAsync(userId);
        var handler = _serviceProvider.GetRequiredService<LegendLeagueHandler>();

        await _executor.ExecuteActionsAsync(context, [handler]);
    }

    /// <summary>
    /// 仅执行自动时空洞窟
    /// </summary>
    public async Task AutoLocalRaidAsync(long userId)
    {
        var context = await _accountManager.GetOrCreateAsync(userId);
        var handler = _serviceProvider.GetRequiredService<LocalRaidHandler>();

        await _executor.ExecuteActionsAsync(context, [handler]);
    }

    /// <summary>
    /// 仅执行自动竞技场对战
    /// </summary>
    public async Task AutoArenaPvpAsync(long userId)
    {
        var context = await _accountManager.GetOrCreateAsync(userId);
        var handler = _serviceProvider.GetRequiredService<ArenaPvpHandler>();

        await _executor.ExecuteActionsAsync(context, [handler]);
    }

    /// <summary>
    /// 领取所有任务奖励
    /// </summary>
    public async Task ClaimMissionRewardsAsync(long userId)
    {
        var context = await _accountManager.GetOrCreateAsync(userId);
        var handler = _serviceProvider.GetRequiredService<MissionRewardHandler>();

        await _executor.ExecuteActionsAsync(context, [handler]);
    }

    /// <summary>
    /// 领取自动战斗奖励
    /// </summary>
    public async Task GetAutoBattleRewardAsync(long userId)
    {
        var context = await _accountManager.GetOrCreateAsync(userId);
        var handler = _serviceProvider.GetRequiredService<AutoBattleRewardHandler>();

        await _executor.ExecuteActionsAsync(context, [handler]);
    }

    /// <summary>
    /// 执行BOSS快速战斗
    /// </summary>
    public async Task BossQuickBattleAsync(long userId)
    {
        var context = await _accountManager.GetOrCreateAsync(userId);
        var handler = _serviceProvider.GetRequiredService<BossQuickBattleHandler>();

        await _executor.ExecuteActionsAsync(context, [handler]);
    }

    /// <summary>
    /// 执行BOSS高速战斗
    /// </summary>
    public async Task BossHighSpeedBattleAsync(long userId)
    {
        var context = await _accountManager.GetOrCreateAsync(userId);
        var handler = _serviceProvider.GetRequiredService<BossHighSpeedBattleHandler>();

        await _executor.ExecuteActionsAsync(context, [handler]);
    }

    /// <summary>
    /// 执行自动BOSS挑战
    /// </summary>
    public async Task AutoBossChallengeAsync(long userId)
    {
        var context = await _accountManager.GetOrCreateAsync(userId);
        var handler = _serviceProvider.GetRequiredService<AutoBossChallengeHandler>();

        await _executor.ExecuteActionsAsync(context, [handler]);
    }
}
