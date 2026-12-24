using Quartz;
using MementoMori.Api.Handlers;
using MementoMori.Api.Infrastructure;
using MementoMori.Api.Models;
using MementoMori.Api.Services;

namespace MementoMori.Api.Jobs;

/// <summary>
/// 自动部署公会战防守队伍任务
/// </summary>
public class GuildBattleDeployDefenseJob : AccountJobBase
{
    private readonly ActionExecutor _executor;

    public GuildBattleDeployDefenseJob(
        AccountManager accountManager,
        ILogger<GuildBattleDeployDefenseJob> logger,
        IServiceProvider serviceProvider,
        ActionExecutor executor)
        : base(accountManager, logger, serviceProvider)
    {
        _executor = executor;
    }

    protected override async Task ExecuteAsync(IJobExecutionContext context, AccountContext accountContext)
    {
        var userId = accountContext.AccountInfo.UserId;

        using var scope = ServiceProvider.CreateScope();
        var settingService = scope.ServiceProvider.GetRequiredService<PlayerSettingService>();
        var config = await settingService.GetSettingAsync<GameConfig.AutoJobModel>(userId, SettingKeys.AutoJob);
        if (config is not { AutoDeployGuildDefense: true })
        {
            Logger.LogDebug("User {UserId} has not enabled AutoDeployGuildDefense, skipping.", userId);
            return;
        }

        Logger.LogInformation("Starting GuildBattleDeployDefenseJob for user {UserId}", userId);
        var handler = scope.ServiceProvider.GetRequiredService<GuildDefenseHandler>();
        await _executor.ExecuteActionsAsync(accountContext, [handler]);
    }
}
