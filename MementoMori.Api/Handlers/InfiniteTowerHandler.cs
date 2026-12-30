using MementoMori.Api.Extensions;
using MementoMori.Api.Infrastructure;
using MementoMori.Ortega.Share.Data.Item;
using MementoMori.Api.Services;
using MementoMori.Ortega.Share;
using MementoMori.Ortega.Share.Data;
using MementoMori.Ortega.Share.Data.ApiInterface.TowerBattle;
using MementoMori.Ortega.Share.Data.ApiInterface.User;
using MementoMori.Ortega.Share.Enums;

namespace MementoMori.Api.Handlers;

/// <summary>
/// 无限塔快速战斗处理器
/// </summary>
[RegisterTransient]
[AutoConstructor]
public partial class InfiniteTowerHandler : IGameActionHandler
{
    private readonly ILogger<InfiniteTowerHandler> _logger;
    private readonly JobLogger _jobLogger;

    public string ActionName => Text.T("ActionInfiniteTower");

    private bool IsBossBattleQuickAvailable(UserSyncData syncData)
    {
        var vip = Masters.VipTable.GetByLevel(syncData.UserStatusDtoInfo.Vip);
        var isQuickAvailable = vip.IsQuickBossBattleAvailable;
        if (!isQuickAvailable) isQuickAvailable = syncData.UserBattleBossDtoInfo.BossClearMaxQuestId >= Masters.OpenContentTable.GetByOpenCommandType(OpenCommandType.BossBattleQuick).OpenContentValue;

        return isQuickAvailable;
    }


    public Task ExecuteAsync(AccountContext context) => ExecuteAsync(context, CancellationToken.None);

    public async Task ExecuteAsync(AccountContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var userId = context.AccountInfo.UserId;
        var nm = context.NetworkManager;

        await _jobLogger.LogAsync(userId, Text.T("TowerInfiniteQuickStarting"));

        try
        {
            // 从服务器刷新最新用户数据，避免使用过期的本地缓存
            var userData = await nm.SendRequest<GetUserDataRequest, GetUserDataResponse>(new GetUserDataRequest());
            var tower = userData.UserSyncData.UserTowerBattleDtoInfos.FirstOrDefault(d => d.TowerType == TowerType.Infinite);
            if (tower == null || tower.MaxTowerBattleId <= 0)
            {
                await _jobLogger.LogAsync(userId, Text.T("TowerInfiniteNoData"));
                return;
            }

            var targetFloorId = Math.Max(1, tower.MaxTowerBattleId - 1);

            // 检查是否有快速战斗资格
            var isBossBattleQuickAvailable = IsBossBattleQuickAvailable(nm.UserSyncData);
            if (!isBossBattleQuickAvailable)
            {
                isBossBattleQuickAvailable = nm.UserSyncData.UserBattleBossDtoInfo.BossClearMaxQuestId >=
                    Masters.OpenContentTable.GetByOpenCommandType(OpenCommandType.BossBattleQuick).OpenContentValue;
            }

            // 每天最多 3 次免费，逐次向服务器请求，由服务器剩余次数决定
            const int maxAttempts = 3;
            _logger.LogInformation("Infinite tower battle for user {UserId}: TargetFloorId={TargetFloorId}, MaxTowerBattleId={MaxFloorId}, MaxAttempts={MaxAttempts}, QuickAvailable={QuickAvailable}", userId, targetFloorId, tower.MaxTowerBattleId, maxAttempts, isBossBattleQuickAvailable);
            if (isBossBattleQuickAvailable)
            {
                for (var i = 0; i < maxAttempts; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var diamonds = nm.UserSyncData.GetUserItemCount(ItemType.CurrencyFree, isAnyCurrency: true);
                    await nm.SendRequest<TowerBattleQuickRequest, TowerBattleQuickResponse>(
                        new TowerBattleQuickRequest
                        {
                            TargetTowerType = TowerType.Infinite,
                            TowerBattleQuestId = targetFloorId,
                            QuickCount = 1
                        });
                    var spent = diamonds - nm.UserSyncData.GetUserItemCount(ItemType.CurrencyFree, isAnyCurrency: true);
                    if (spent > 0)
                    {
                        await _jobLogger.LogAsync(userId, Text.T("TowerInfiniteSpentDiamonds", spent), "Error");
                        break;
                    }
                    await _jobLogger.LogAsync(userId, Text.T("TowerInfiniteQuickDone"));
                    if (i < maxAttempts - 1) await Task.Delay(300, cancellationToken);
                }
            }
            else
            {
                // 非快速模式，向服务器请求战斗直至剩余次数用尽
                for (var i = 0; i < maxAttempts; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await nm.SendRequest<StartRequest, StartResponse>(
                        new StartRequest
                        {
                            TargetTowerType = TowerType.Infinite,
                            TowerBattleQuestId = targetFloorId
                        });
                }
                await _jobLogger.LogAsync(userId, Text.T("TowerInfiniteNormalDone"));
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (NetworkManager.ApiErrorException ex) when (ex.Message.Contains("NotEnoughChallengeCount"))
        {
            await _jobLogger.LogAsync(userId, Text.T("TowerInfiniteNotEnoughAttempts"));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "无限塔战斗失败 for user {UserId}", userId);
        }
    }
}
