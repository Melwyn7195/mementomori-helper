using MementoMori.Api.Infrastructure;
using MementoMori.Api.Services;
using MementoMori.Ortega.Share;
using MementoMori.Ortega.Share.Data.ApiInterface.Battle;
using MementoMori.Ortega.Share.Data.ApiInterface.Quest;
using MementoMori.Ortega.Share.Data.ApiInterface.User;
using MementoMori.Ortega.Share.Data.Battle.Result;

namespace MementoMori.Api.Handlers;

/// <summary>
/// BOSS快速战斗处理器（快速战斗3次）
/// </summary>
[RegisterTransient]
[AutoConstructor]
public partial class BossQuickBattleHandler : IGameActionHandler
{
    private readonly ILogger<BossQuickBattleHandler> _logger;
    private readonly JobLogger _jobLogger;

    public string ActionName => Text.T("ActionBossQuickBattle");

    public async Task ExecuteAsync(AccountContext context)
    {
        var userId = context.AccountInfo.UserId;
        var nm = context.NetworkManager;

        await _jobLogger.LogAsync(userId, Text.T("BossQuickStarting"));

        try
        {
            // 从服务器刷新最新用户数据，避免使用过期的本地缓存
            var userData = await nm.SendRequest<GetUserDataRequest, GetUserDataResponse>(new GetUserDataRequest());
            var bossInfo = userData.UserSyncData.UserBattleBossDtoInfo;

            // 获取当前BOSS关卡（扫荡上一关，至少为1）
            var bossClearMaxQuestId = bossInfo.BossClearMaxQuestId;
            if (bossClearMaxQuestId <= 0)
            {
                await _jobLogger.LogAsync(userId, Text.T("BossNotEnoughAttempts"));
                return;
            }

            var targetQuestId = Math.Max(1, bossClearMaxQuestId - 1);
            var maxAttempts = (int)OrtegaConst.BattleBoss.MaxBossBattleFreeCount;

            // 检查是否可用快速战斗功能
            bool isQuickAvailable = await IsBossBattleQuickAvailable(nm);
            _logger.LogInformation("Boss quick battle for user {UserId}: TargetQuestId={TargetQuestId}, BossClearMaxQuestId={MaxQuestId}, MaxAttempts={MaxAttempts}, QuickAvailable={QuickAvailable}", userId, targetQuestId, bossClearMaxQuestId, maxAttempts, isQuickAvailable);

            if (isQuickAvailable)
            {
                // 逐次向服务器请求快速战斗，由服务器剩余次数决定实际执行次数
                for (var i = 0; i < maxAttempts; i++)
                {
                    var bossQuickResponse = await nm.SendRequest<BossQuickRequest, BossQuickResponse>(
                        new BossQuickRequest
                        {
                            QuestId = targetQuestId,
                            QuickCount = 1
                        });

                    if (bossQuickResponse.BattleRewardResult != null)
                    {
                        await _jobLogger.LogAsync(userId, Text.T("BossQuickDone"));
                        await LogBattleReward(userId, bossQuickResponse.BattleRewardResult);
                    }

                    if (i < maxAttempts - 1) await Task.Delay(300);
                }
            }
            else
            {
                // 普通模式，向服务器请求战斗直至剩余次数用尽
                await _jobLogger.LogAsync(userId, Text.T("BossQuickUsingNormal"));
                
                for (var i = 0; i < maxAttempts; i++)
                {
                    try
                    {
                        var bossResponse = await nm.SendRequest<BossRequest, BossResponse>(
                            new BossRequest
                            {
                                QuestId = targetQuestId
                            });

                        if (bossResponse.BattleRewardResult == null)
                        {
                            await _jobLogger.LogAsync(userId, Text.T("BossQuickNoReward", i + 1));
                            continue;
                        }

                        await _jobLogger.LogAsync(userId, Text.T("BossQuickBattleDone", i + 1));
                        await LogBattleReward(userId, bossResponse.BattleRewardResult);

                        // 延迟一下，避免请求过快
                        if (i < maxAttempts - 1) await Task.Delay(500);
                    }
                    catch (Exception ex) when (ex.Message.Contains("NotEnoughBossChallengeCount"))
                    {
                        await _jobLogger.LogAsync(userId, Text.T("BossNotEnoughAttempts"));
                        break;
                    }
                }
            }
        }
        catch (Exception ex) when (ex.Message.Contains("BattleBossNotEnoughBossChallengeCount"))
        {
            await _jobLogger.LogAsync(userId, Text.T("BossNotEnoughAttempts"));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in BossQuickBattleHandler for user {UserId}", userId);
            await _jobLogger.LogAsync(userId, Text.T("BossQuickFailed", ex.Message), "Error");
            throw;
        }
    }

    private async Task<bool> IsBossBattleQuickAvailable(NetworkManager nm)
    {
        // 检查VIP是否解锁快速战斗功能
        var vipLevel = nm.UserSyncData.UserStatusDtoInfo.Vip;
        var vipTable = MementoMori.Ortega.Share.Masters.VipTable.GetByLevel(vipLevel);
        
        if (vipTable.IsQuickBossBattleAvailable)
        {
            return true;
        }

        // 检查是否通过关卡进度解锁
        var bossClearMaxQuestId = nm.UserSyncData.UserBattleBossDtoInfo.BossClearMaxQuestId;
        var openContent = MementoMori.Ortega.Share.Masters.OpenContentTable.GetByOpenCommandType(
            MementoMori.Ortega.Share.Enums.OpenCommandType.BossBattleQuick);
        
        return bossClearMaxQuestId >= openContent.OpenContentValue;
    }

    private async Task LogBattleReward(long userId, BattleRewardResult rewardResult)
    {
        if (rewardResult.FixedItemList?.Count > 0)
        {
            var items = string.Join(", ", rewardResult.FixedItemList.Select(i => $"{i.ItemType}:{i.ItemId} x{i.ItemCount}"));
            await _jobLogger.LogAsync(userId, Text.T("BossFixedRewards", items));
        }
        if (rewardResult.DropItemList?.Count > 0)
        {
            var items = string.Join(", ", rewardResult.DropItemList.Select(i => $"{i.ItemType}:{i.ItemId} x{i.ItemCount}"));
            await _jobLogger.LogAsync(userId, Text.T("BossDropRewards", items));
        }
    }
}
