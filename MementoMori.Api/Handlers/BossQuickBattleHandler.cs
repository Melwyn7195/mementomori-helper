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
            var remaining = (int)Math.Max(0, OrtegaConst.BattleBoss.MaxBossBattleFreeCount - bossInfo.BossTodayWinCount);
            if (remaining <= 0)
            {
                _logger.LogInformation("Boss quick battle skipped for user {UserId}: no free attempts remaining (BossTodayWinCount={TodayWinCount})", userId, bossInfo.BossTodayWinCount);
                await _jobLogger.LogAsync(userId, Text.T("BossNotEnoughAttempts"));
                return;
            }
            
            // 检查是否可用快速战斗功能
            bool isQuickAvailable = await IsBossBattleQuickAvailable(nm);
            _logger.LogInformation("Boss quick battle for user {UserId}: TargetQuestId={TargetQuestId}, BossClearMaxQuestId={MaxQuestId}, Remaining={Remaining}, QuickAvailable={QuickAvailable}", userId, targetQuestId, bossClearMaxQuestId, remaining, isQuickAvailable);

            if (isQuickAvailable)
            {
                // 使用快速战斗功能（最多执行剩余免费次数）
                var bossQuickResponse = await nm.SendRequest<BossQuickRequest, BossQuickResponse>(
                    new BossQuickRequest
                    {
                        QuestId = targetQuestId,
                        QuickCount = remaining
                    });

                if (bossQuickResponse.BattleRewardResult != null)
                {
                    await _jobLogger.LogAsync(userId, Text.T("BossQuickDone"));
                    await LogBattleReward(userId, bossQuickResponse.BattleRewardResult);
                }
            }
            else
            {
                // 普通模式，执行剩余免费次数单独战斗
                await _jobLogger.LogAsync(userId, Text.T("BossQuickUsingNormal"));
                
                for (var i = 0; i < remaining; i++)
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
                        if (i < remaining - 1) await Task.Delay(500);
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
